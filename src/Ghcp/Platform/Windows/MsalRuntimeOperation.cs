using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghcp.Platform.Windows;

internal sealed class MsalRuntimeOperation<T> : MsalRuntimeCompletion.ITarget where T : class
{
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
    private int abandoned;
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
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            Drop();
            DropCallback();
            return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "MSALRuntime operation cancelled");
        }

        nint startError;
        nint handle;
        try
        {
            (startError, handle) = startCall(cookiePointer);
        }
        catch (Exception ex)
        {
            lock (sync)
            {
                startFailure = M365BrokerResults.Fail<T>(
                    M365FailureClass.Backend, "MSALRuntime start call failed: " + ex.GetType().Name);
            }

            Drop();
            DropCallback();
            return await completion.Task;
        }

        lock (sync)
        {
            asyncHandle = handle;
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

    private M365BrokerResult<T> Abandon(M365FailureClass reason, string message)
    {
        lock (sync)
        {
            // The last reference commits its outcome under this lock before it releases admission, so
            // a deadline that fires while that release is still in flight returns the received result
            // instead of abandoning it. `completion` is published later, after the release.
            if (committed is { } committedOutcome)
            {
                return committedOutcome;
            }

            if (Interlocked.Exchange(ref abandoned, 1) == 0)
            {
                abandonment.Started();
            }
        }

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

        return M365BrokerResults.Fail<T>(reason, message);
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
            abandonedNow = Volatile.Read(ref abandoned) != 0;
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
