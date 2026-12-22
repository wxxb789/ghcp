using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Windows;

internal sealed class MsalRuntimeOperation<T> : MsalRuntimeCompletion.ITarget where T : class
{
    private const int Pending = 0;
    private const int Abandoned = 1;
    private const int Completed = 2;

    /// <summary>
    /// Where the synchronous native start call stands. Every transition happens under <see cref="sync"/>,
    /// so the handoff between the start call returning and a caller cancellation that raced it is one
    /// step: either the start result wins and the waiting path observes the cancellation, or the
    /// cancellation wins and the start result is settled by the export's start-error ownership rule.
    /// </summary>
    private enum StartPhase
    {
        Starting,
        Started,
        Failed,
        AbandonedDuringStart,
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
    private readonly TaskCompletionSource<M365BrokerResult<T>> completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object sync = new();
    private int count = 2;
    private int callbackDropped;
    private int callbackClaimed;
    private int cookieFreed;
    private int cookieKept;
    private int resourcesReleased;
    private int arbitration;
    private bool counted;
    private StartPhase phase = StartPhase.Starting;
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
        Action? onCallback = null)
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
            Drop();
            DropCallback();
            return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "MSALRuntime operation cancelled");
        }

        // The native start call is synchronous: a caller cancellation that arrives while it blocks is
        // observed here, settles the arbitration and keeps the stuck call counted against the
        // abandonment cap until it returns and its handle is cancelled.
        using CancellationTokenRegistration interrupted = cancellationToken.Register(
            static state => ((MsalRuntimeOperation<T>)state!).OnCancelledDuringStart(), this);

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
            // The cancellation won the handoff. The export's start-error ownership rule still decides how
            // many references this failed start owns: an error return that never invokes the callback
            // releases the callback reference here too, so a canceled start error keeps no cookie, native
            // input, admission or abandonment slot.
            if (startError != 0)
            {
                _ = abi.ReleaseError(startError);
                if (keepStartErrorCookie)
                {
                    Volatile.Write(ref cookieKept, 1);
                    ReleaseResources(includeCookie: false);
                    Drop();
                }
                else
                {
                    Drop();
                    DropCallback();
                }

                return AbandonedStartFailure(cancellationToken);
            }

            Drop();
            CancelAsyncHandle();
            return AbandonedStartFailure(cancellationToken);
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
                    Volatile.Write(ref cookieKept, 1);
                    ReleaseResources(includeCookie: false);
                    return failure;
                }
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

    public void OnComplete(nint result)
    {
        onCallback?.Invoke();
        if (Interlocked.Exchange(ref callbackClaimed, 1) != 0)
        {
            return;
        }

        lock (sync)
        {
            rawResult = result;
        }

        if (Volatile.Read(ref cookieKept) != 0)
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
            if (phase != StartPhase.Starting)
            {
                return;
            }

            phase = StartPhase.AbandonedDuringStart;
            _ = TryAbandon();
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
        if (arbitration != Pending)
        {
            return false;
        }

        arbitration = Abandoned;
        if (!counted)
        {
            counted = true;
            abandonment.Started();
        }

        return true;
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
        bool abandonedNow;
        bool rejected;
        M365BrokerResult<T> result;
        lock (sync)
        {
            abandonedNow = arbitration == Abandoned;
            result = startFailure ?? outcome
                ?? M365BrokerResults.Fail<T>(M365FailureClass.Backend, "MSALRuntime completion produced no result");
            rejected = abandonedNow || startFailure is not null || result.Value is null;
            if (rejected && outcome?.Value is IDisposable resource)
            {
                lateResource = resource;
            }

            if (abandonedNow)
            {
                abandonment.Ended();
            }
            else
            {
                arbitration = Completed;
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
                if (!abandonedNow)
                {
                    completion.TrySetResult(result);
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
