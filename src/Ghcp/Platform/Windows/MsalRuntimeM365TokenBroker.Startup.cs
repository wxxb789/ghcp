namespace Ghcp.Platform.Windows;

internal sealed partial class MsalRuntimeM365TokenBroker
{
    private async ValueTask<M365BrokerResult<MsalRuntimeModule>> EnsureStartedAsync(
        bool readOnly, CancellationToken cancellationToken)
    {
        M365BrokerResult<MsalRuntimeModule> prepared;
        try
        {
            // A read-only caller is reporting availability: the probe must not remove a rejected image
            // nor record a backoff, so the state it observed stays exactly as it found it.
            prepared = readOnly
                ? await provisioner.CheckModuleAsync(cancellationToken)
                : await provisioner.AcquireModuleAsync(cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(
                M365FailureClass.Unavailable, "MSALRuntime broker disposed");
        }

        if (prepared.Failure is { } failure)
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(failure);
        }

        if (prepared.Value is not { } module)
        {
            return M365BrokerResults.Fail<MsalRuntimeModule>(
                M365FailureClass.Unavailable, "MSALRuntime module unavailable");
        }

        lock (lifetimeSync)
        {
            if (disposed != 0)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(
                    M365FailureClass.Unavailable, "MSALRuntime broker disposed");
            }

            if (startupFailure is { } failed)
            {
                return M365BrokerResults.Fail<MsalRuntimeModule>(failed);
            }

            if (started)
            {
                return M365BrokerResults.Success(module);
            }
        }

        await startupGate.WaitAsync(cancellationToken);
        try
        {
            lock (lifetimeSync)
            {
                if (started)
                {
                    return M365BrokerResults.Success(module);
                }

                if (disposed != 0)
                {
                    return M365BrokerResults.Fail<MsalRuntimeModule>(
                        M365FailureClass.Unavailable, "MSALRuntime broker disposed");
                }

                if (startupFailure is { } failed)
                {
                    return M365BrokerResults.Fail<MsalRuntimeModule>(failed);
                }
            }

            string? missing = MsalRuntimeSelfCheck.Check(abi, module.Handle);
            if (missing is not null)
            {
                return FailStartup("MSALRuntime self-check failed: missing export " + missing);
            }

            // Never hold lifetimeSync across the native call: Dispose must be able to run while a
            // stalled Startup blocks this operation.
            nint startupError = processLifetime.EnsureStarted(() =>
            {
                nint error = abi.Startup();
                if (error == 0)
                {
                    abi.SetIsPiiEnabled(0);
                }

                return error;
            });
            if (startupError != 0)
            {
                M365BrokerFailure decoded = ReadError(startupError);
                return FailStartup("MSALRuntime Startup failed (status " + decoded.Code + ")", decoded.Code);
            }

            bool closed;
            lock (lifetimeSync)
            {
                closed = admissionClosed;
                if (!closed)
                {
                    started = true;
                }
            }

            if (closed)
            {
                // Dispose ran while the native runtime was starting; drop the registration it
                // could not see and let the last operation finish the shutdown.
                processLifetime.ReleaseBroker();
                TryCompleteShutdown();
                return M365BrokerResults.Fail<MsalRuntimeModule>(
                    M365FailureClass.Unavailable, "MSALRuntime broker disposed");
            }

            return M365BrokerResults.Success(module);
        }
        finally
        {
            startupGate.Release();
        }
    }

    private M365BrokerResult<MsalRuntimeModule> FailStartup(string cause, int? code = null)
    {
        var failure = new M365BrokerFailure(M365FailureClass.Unavailable, code, cause);
        lock (lifetimeSync)
        {
            // The cached failure keeps its native code: a later caller must see the same class, code and
            // cause the first failed startup reported, not a code-less restatement.
            startupFailure = failure;
        }

        return M365BrokerResults.Fail<MsalRuntimeModule>(failure);
    }
}
