namespace Ghcp.Platform.Windows;

internal sealed class WinRtAsyncCompletion<T>(
    WinRtAbi abi, BrokerAbandonment abandonment, Func<nint, M365BrokerResult<T>> read, Action releaseInputs) where T : class
{
    private readonly object sync = new();
    private readonly TaskCompletionSource<M365BrokerResult<T>> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Start and Invoke each own one reference, including when put_Completed invokes inline.
    private int count = 2;
    private int callbackClaimed;
    private bool abandoned;
    private M365BrokerResult<T>? outcome;
    private M365BrokerResult<T>? startFailure;
    private nint operation;
    private nint info;

    internal async ValueTask<M365BrokerResult<T>> RunAsync(
        Func<nint> start, Guid handlerIid, TimeSpan timeout, TimeProvider time, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            operation = start();
            info = abi.Query(operation, WinRtIds.AsyncInfo);
            abi.SetCompleted(operation, handlerIid, Invoke);
        }
        catch (WinRtCallException error)
        {
            startFailure = Failure("WinRT operation could not start", error.Code);
            DropCallback();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            startFailure = M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "WinRT operation cancelled");
            DropCallback();
        }
        finally
        {
            Drop();
        }

        try
        {
            return await completion.Task.WaitAsync(timeout, time, ct);
        }
        catch (TimeoutException)
        {
            return Abandon(M365FailureClass.Timeout);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Abandon(M365FailureClass.Cancelled);
        }
    }

    private M365BrokerResult<T> Abandon(M365FailureClass reason)
    {
        lock (sync)
        {
            if (completion.Task.IsCompletedSuccessfully)
            {
                return completion.Task.Result;
            }

            abandoned = true;
            abandonment.Started();
        }

        if (TryBorrow())
        {
            try
            {
                abi.AddRef(operation);
                try
                {
                    abi.Cancel(info);
                }
                finally
                {
                    abi.Release(operation);
                }
            }
            finally
            {
                Drop();
            }
        }

        return M365BrokerResults.Fail<T>(reason, reason == M365FailureClass.Timeout
            ? "WinRT operation deadline exceeded" : "WinRT operation cancelled");
    }

    private bool TryBorrow()
    {
        int observed = Volatile.Read(ref count);
        while (observed > 0)
        {
            abi.BeforeCancelBorrow();
            int previous = Interlocked.CompareExchange(ref count, observed + 1, observed);
            if (observed == previous)
            {
                return true;
            }

            observed = previous;
        }

        return false;
    }

    private void Invoke(int status)
    {
        if (Interlocked.Exchange(ref callbackClaimed, 1) != 0)
        {
            return;
        }

        try
        {
            if (status == 1)
            {
                using var result = new WinRtRef(abi, abi.Pointer(operation, WinRtIds.GetResults));
                outcome = read(result.Handle);
            }
            else
            {
                outcome = status switch
                {
                    2 => M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "WinRT operation cancelled"),
                    3 => Failure("WinRT async error", abi.Integer(info, WinRtIds.AsyncError)),
                    _ => Failure("unexpected WinRT async status", status),
                };
            }
        }
        catch (WinRtCallException error)
        {
            outcome = Failure("WinRT completion failed", error.Code);
        }
        finally
        {
            Drop();
        }
    }

    private void DropCallback()
    {
        if (Interlocked.Exchange(ref callbackClaimed, 1) == 0)
        {
            Drop();
        }
    }

    private void Drop()
    {
        if (Interlocked.Decrement(ref count) != 0)
        {
            return;
        }

        // Cancel's counted borrow keeps Close and the final Release out of its way.
        if (info != 0)
        {
            abi.Close(info);
            abi.Release(info);
        }

        if (operation != 0)
        {
            abi.Release(operation);
        }

        releaseInputs();
        lock (sync)
        {
            if (abandoned)
            {
                if (outcome?.Value is IDisposable late)
                {
                    late.Dispose();
                }

                abandonment.Ended();
            }
            else
            {
                if (startFailure is not null && outcome?.Value is IDisposable early)
                {
                    early.Dispose();
                }

                completion.TrySetResult(startFailure ?? outcome ?? Failure("WinRT completion produced no result"));
            }
        }
    }

    private static M365BrokerResult<T> Failure(string message, int? code = null) =>
        M365BrokerResults.Fail<T>(M365FailureClass.Backend, message, code);
}
