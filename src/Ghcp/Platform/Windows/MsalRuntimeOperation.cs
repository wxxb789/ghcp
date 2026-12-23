using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Windows;

internal sealed class MsalRuntimeOperation<T> : MsalRuntimeCompletion.ITarget where T : class
{
    /// <summary>
    /// Where the synchronous native start call stands. Every transition happens under <see cref="sync"/>,
    /// together with the arbitration decision, so the handoff between the start call returning and a
    /// caller cancellation that raced it is one step: either the start result wins and the waiting path
    /// observes the cancellation, or the cancellation wins and the start result is settled by the
    /// export's start-error ownership rule.
    /// </summary>
    private enum StartPhase
    {
        /// <summary>No native call has been admitted yet, so nothing exists to abandon.</summary>
        NotStarted,
        Starting,
        Started,
        Failed,
        AbandonedDuringStart,
        /// <summary>The cancellation won before admission: the export is never called at all.</summary>
        CancelledBeforeStart,
    }

    /// <summary>Who decided the outcome: nobody yet, an abandonment (cancel or deadline), or the commit.</summary>
    private enum Arbitration
    {
        Pending,
        Abandoned,
        Completed,
    }

    private readonly MsalRuntimeAbi abi;
    private readonly BrokerAbandonment abandonment;
    private readonly Func<nint, M365BrokerResult<T>> readError;
    private readonly Func<nint, M365BrokerResult<T>> readResult;
    private readonly Action<nint> releaseRawResult;
    private readonly Action releaseInputs;
    private readonly bool keepStartErrorCookie;
    private readonly Action? releaseRejected;
    private readonly Action? releaseAdmission;
    private readonly Action? onCallback;
    private readonly Action? beforeStart;
    private readonly TaskCompletionSource<M365BrokerResult<T>> completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object sync = new();
    private int count = 2;
    private int callbackDropped;
    private int callbackClaimed;
    private int cookieFreed;
    private int resourcesReleased;
    private int cookieKept;
    private bool abandonmentOutstanding;
    private StartPhase phase = StartPhase.NotStarted;
    private Arbitration arbitration = Arbitration.Pending;
    private nint asyncHandle;
    private nint rawResult;
    private GCHandle cookie;
    private M365BrokerResult<T>? startFailure;
    private M365BrokerResult<T>? outcome;
    private M365BrokerResult<T>? committed;

    internal MsalRuntimeOperation(
        MsalRuntimeAbi abi,
        BrokerAbandonment abandonment,
        Func<nint, M365BrokerResult<T>> readError,
        Func<nint, M365BrokerResult<T>> readResult,
        Action<nint> releaseRawResult,
        Action releaseInputs,
        bool keepStartErrorCookie,
        Action? releaseRejected = null,
        Action? releaseAdmission = null,
        Action? onCallback = null,
        Action? beforeStart = null)
    {
        this.abi = abi;
        this.abandonment = abandonment;
        this.readError = readError;
        this.readResult = readResult;
        this.releaseRawResult = releaseRawResult;
        this.releaseInputs = releaseInputs;
        this.keepStartErrorCookie = keepStartErrorCookie;
        this.releaseRejected = releaseRejected;
        this.releaseAdmission = releaseAdmission;
        this.onCallback = onCallback;
        this.beforeStart = beforeStart;
    }

    internal async ValueTask<M365BrokerResult<T>> RunAsync(
        Func<nint, (nint Error, nint AsyncHandle)> startCall,
        TimeSpan timeout,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        cookie = GCHandle.Alloc(this, GCHandleType.Normal);
        nint cookiePointer = GCHandle.ToIntPtr(cookie);
        if (cancellationToken.IsCancellationRequested)
        {
            // Never admitted: no native call exists, so there is nothing to abandon or cancel.
            Drop();
            DropCallback();
            return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "MSALRuntime operation cancelled");
        }

        // The native start call is synchronous: a caller cancellation that arrives while it blocks is
        // observed by this registration, settles the arbitration and keeps the stuck call counted against
        // the abandonment cap until it returns and its handle is cancelled.
        using CancellationTokenRegistration interrupted = cancellationToken.Register(
            static state => ((MsalRuntimeOperation<T>)state!).OnCancelledDuringStart(), this);

        beforeStart?.Invoke();

        if (!TryAdmit(cancellationToken))
        {
            // The cancellation won before the export was admitted, so no native call exists: nothing is
            // abandoned and the abandonment cap never sees this caller.
            Drop();
            DropCallback();
            return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "MSALRuntime operation cancelled");
        }

        nint startError;
        nint handle;
        bool abandoned;
        try
        {
            (startError, handle) = startCall(cookiePointer);
            abandoned = SettleStart(startError, handle);
        }
        catch (Exception ex)
        {
            bool cancelledFirst;
            lock (sync)
            {
                startFailure = M365BrokerResults.Fail<T>(
                    M365FailureClass.Backend, "MSALRuntime start call failed: " + ex.GetType().Name);
                cancelledFirst = phase == StartPhase.AbandonedDuringStart;
                if (!cancelledFirst)
                {
                    phase = StartPhase.Failed;
                }
            }

            Drop();
            DropCallback();
            return cancelledFirst ? AbandonedStartFailure(cancellationToken) : await completion.Task;
        }

        if (abandoned)
        {
            return SettleAbandonedStart(startError, cancellationToken);
        }

        if (startError != 0)
        {
            bool keepCookie = keepStartErrorCookie;
            try
            {
                M365BrokerResult<T> failure = readError(startError);
                lock (sync)
                {
                    startFailure = failure;
                }

                if (keepCookie)
                {
                    ReleaseResources(includeCookie: false);
                    return failure;
                }
            }
            catch (Exception ex)
            {
                // Record the start failure BEFORE Drop()/DropCallback() so FinishDrop() releases any
                // inline-decoded AccountBatch instead of treating it as a delivered success.
                lock (sync)
                {
                    startFailure ??= M365BrokerResults.Fail<T>(
                        M365FailureClass.Backend, ex.Message);
                }

                // A decode that throws must not keep the native inputs or the borrowed account alive: the
                // same release the settled paths take still runs, including when the start-error cookie is
                // retained for a callback that may still arrive.
                ReleaseResources(includeCookie: false);
                throw;
            }
            finally
            {
                Drop();
                if (!keepCookie)
                {
                    DropCallback();
                }
            }

            return await completion.Task;
        }

        Drop();
        try
        {
            return await completion.Task.WaitAsync(timeout, time, cancellationToken);
        }
        catch (TimeoutException)
        {
            return Abandon(M365FailureClass.Timeout, "MSALRuntime operation deadline exceeded");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Abandon(M365FailureClass.Cancelled, "MSALRuntime operation cancelled");
        }
    }

    /// <summary>
    /// Settles a start call that returned after the cancellation won the handoff. The export's
    /// start-error ownership rule still decides how many references this failed start owns: an error
    /// return that never invokes the callback releases the callback reference here too, so a cancelled
    /// start error keeps no cookie, native input, admission or abandonment slot.
    /// </summary>
    private M365BrokerResult<T> SettleAbandonedStart(nint startError, CancellationToken cancellationToken)
    {
        if (startError != 0)
        {
            _ = abi.ReleaseError(startError);
            if (keepStartErrorCookie)
            {
                // The retained cookie reference waits for a callback the export says may still arrive.
                ReleaseResources(includeCookie: false);
                lock (sync)
                {
                    // The start call returned, so no native call is hung: the abandonment slot taken
                    // when the cancellation won is released now instead of at a callback that a
                    // repeated cancelled discovery start would never deliver.
                    SettleAbandonment();
                }

                Drop();
            }
            else
            {
                Drop();
                DropCallback();
            }

            return AbandonedStartFailure(cancellationToken);
        }

        // The start call published an async handle after the cancellation won. Cancel it while this
        // call still holds its own reference, and only then drop: the handle is never released before
        // CancelAsyncOperation has returned, and a callback reference keeps it alive until then.
        CancelAsyncHandle();
        Drop();
        return AbandonedStartFailure(cancellationToken);
    }

    public void OnComplete(nint result)
    {
        onCallback?.Invoke();
        if (Interlocked.Exchange(ref callbackClaimed, 1) != 0)
        {
            return;
        }

        bool releaseOnly;
        lock (sync)
        {
            rawResult = result;
            releaseOnly = cookieKept != 0;
        }

        if (releaseOnly)
        {
            return;
        }

        M365BrokerResult<T> decoded;
        try
        {
            decoded = result != 0
                ? readResult(result)
                : M365BrokerResults.Fail<T>(M365FailureClass.Backend, "MSALRuntime completion produced no result");
        }
        catch (Exception)
        {
            decoded = M365BrokerResults.Fail<T>(M365FailureClass.Backend, "MSALRuntime completion could not be read");
        }

        lock (sync)
        {
            outcome = decoded;
        }
    }

    public void OnCallbackReturned() => DropCallback();

    /// <summary>
    /// Settles the operation as abandoned from the cancellation callback; a native result that already
    /// committed wins, and only the caller path observes a cancellation once the start call returned.
    /// </summary>
    private void OnCancelledDuringStart()
    {
        lock (sync)
        {
            if (phase == StartPhase.NotStarted)
            {
                // The start call was never admitted, so no native call exists and an abandonment slot
                // must not be spent: admission observes this phase and returns without calling out.
                phase = StartPhase.CancelledBeforeStart;
                return;
            }

            if (phase != StartPhase.Starting)
            {
                return;
            }

            phase = StartPhase.AbandonedDuringStart;
            _ = TryAbandon();
        }
    }

    /// <summary>
    /// Admits the synchronous native start, or refuses it once the cancellation has won, under the same
    /// lock the start handoff uses. The registration has already run (or runs before this returns), so
    /// the phase and token checks cover both orders.
    /// </summary>
    private bool TryAdmit(CancellationToken cancellationToken)
    {
        lock (sync)
        {
            if (phase == StartPhase.NotStarted && !cancellationToken.IsCancellationRequested)
            {
                phase = StartPhase.Starting;
                return true;
            }

            phase = StartPhase.CancelledBeforeStart;
            return false;
        }
    }

    /// <summary>
    /// Atomic handoff after the start call returns: records the async handle and reports whether a caller
    /// cancellation that arrived while the call blocked already owns the outcome.
    /// </summary>
    private bool SettleStart(nint startError, nint handle)
    {
        lock (sync)
        {
            asyncHandle = handle;
            if (startError != 0 && keepStartErrorCookie)
            {
                // Published under the lock the completion callback reads it under, before this method
                // returns and the error handle is decoded or released: a callback that arrives late only
                // releases its result instead of decoding it over the recorded start failure.
                cookieKept = 1;
            }

            if (phase == StartPhase.AbandonedDuringStart)
            {
                return true;
            }

            phase = startError != 0 ? StartPhase.Failed : StartPhase.Started;
            return false;
        }
    }

    private bool TryAbandon()
    {
        // Caller holds `sync`.
        if (arbitration != Arbitration.Pending)
        {
            return false;
        }

        arbitration = Arbitration.Abandoned;
        if (!abandonmentOutstanding)
        {
            abandonmentOutstanding = true;
            abandonment.Started();
        }

        return true;
    }

    /// <summary>Caller holds <see cref="sync"/>; releases the counted abandonment at most once.</summary>
    private void SettleAbandonment()
    {
        if (!abandonmentOutstanding)
        {
            return;
        }

        abandonmentOutstanding = false;
        abandonment.Ended();
    }

    private static M365BrokerResult<T> AbandonedStartFailure(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "MSALRuntime operation cancelled")
            : M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "MSALRuntime operation deadline exceeded");

    private M365BrokerResult<T> Abandon(M365FailureClass reason, string message)
    {
        bool abandonedNow;
        M365BrokerResult<T>? committedOutcome;
        lock (sync)
        {
            // The last reference commits its outcome under this lock before it releases admission, so
            // a deadline that fires while that release is still in flight returns the received result
            // instead of abandoning it. `completion` is published later, after the release.
            committedOutcome = committed;
            abandonedNow = committedOutcome is null && TryAbandon();
        }

        if (committedOutcome is { } outcome)
        {
            return outcome;
        }

        if (abandonedNow)
        {
            CancelAsyncHandle();
        }

        return M365BrokerResults.Fail<T>(reason, message);
    }

    private void CancelAsyncHandle()
    {
        if (TryBorrowForCancel())
        {
            try
            {
                nint handle;
                lock (sync)
                {
                    handle = asyncHandle;
                }

                if (handle != 0)
                {
                    nint cancelError = abi.CancelAsyncOperation(handle);
                    if (cancelError != 0)
                    {
                        _ = abi.ReleaseError(cancelError);
                    }
                }
            }
            finally
            {
                Drop();
            }
        }
    }

    private bool TryBorrowForCancel()
    {
        int observed = Volatile.Read(ref count);
        while (observed > 0)
        {
            int previous = Interlocked.CompareExchange(ref count, observed + 1, observed);
            if (previous == observed)
            {
                return true;
            }

            observed = previous;
        }

        return false;
    }

    private void DropCallback()
    {
        if (Interlocked.Exchange(ref callbackDropped, 1) == 0)
        {
            try
            {
                ReleaseRawResult();
            }
            finally
            {
                Drop();
            }
        }
    }

    private void ReleaseRawResult()
    {
        nint result;
        lock (sync)
        {
            result = rawResult;
            rawResult = 0;
        }

        if (result != 0)
        {
            releaseRawResult(result);
        }
    }

    private void Drop()
    {
        if (Interlocked.Decrement(ref count) != 0)
        {
            return;
        }

        try
        {
            ReleaseResources(includeCookie: true);
        }
        finally
        {
            FinishDrop();
        }
    }

    private void FinishDrop()
    {
        IDisposable? lateResource = null;
        bool rejected;
        M365BrokerResult<T> result;
        lock (sync)
        {
            bool abandonedNow = arbitration == Arbitration.Abandoned;
            result = startFailure ?? outcome
                ?? M365BrokerResults.Fail<T>(M365FailureClass.Backend, "MSALRuntime completion produced no result");
            rejected = abandonedNow || startFailure is not null || result.Value is null;
            if (rejected && outcome?.Value is IDisposable resource)
            {
                lateResource = resource;
            }

            if (abandonedNow)
            {
                SettleAbandonment();
            }
            else
            {
                arbitration = Arbitration.Completed;
                committed = result;
            }
        }

        try
        {
            if (rejected)
            {
                if (lateResource is not null)
                {
                    lateResource.Dispose();
                }
                else
                {
                    releaseRejected?.Invoke();
                }
            }
        }
        finally
        {
            try
            {
                releaseAdmission?.Invoke();
            }
            finally
            {
                lock (sync)
                {
                    if (arbitration == Arbitration.Completed)
                    {
                        completion.TrySetResult(result);
                    }
                }
            }
        }
    }

    private void ReleaseResources(bool includeCookie)
    {
        if (Interlocked.Exchange(ref resourcesReleased, 1) == 0)
        {
            try
            {
                nint handle;
                lock (sync)
                {
                    handle = asyncHandle;
                    asyncHandle = 0;
                }

                if (handle != 0)
                {
                    nint releaseError = abi.ReleaseAsyncHandle(handle);
                    if (releaseError != 0)
                    {
                        _ = abi.ReleaseError(releaseError);
                    }
                }
            }
            finally
            {
                try
                {
                    releaseInputs();
                }
                finally
                {
                    if (includeCookie)
                    {
                        FreeCookie();
                    }
                }
            }
        }
        else if (includeCookie)
        {
            FreeCookie();
        }
    }

    private void FreeCookie()
    {
        if (Interlocked.Exchange(ref cookieFreed, 1) == 0 && cookie.IsAllocated)
        {
            cookie.Free();
        }
    }
}
