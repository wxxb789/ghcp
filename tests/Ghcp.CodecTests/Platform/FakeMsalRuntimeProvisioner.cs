using Ghcp.Platform;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

internal sealed class FakeMsalRuntimeProvisioner : IMsalRuntimeProvisioner
{
    internal M365BrokerResult<MsalRuntimeModule> ModuleResult { get; set; } =
        M365BrokerResults.Success(new MsalRuntimeModule(0x9001, "fake-module-path", MsalRuntimePins.Version));

    internal M365BrokerResult<M365BackendInstallState> InstallResult { get; set; } =
        M365BrokerResults.Success(new M365BackendInstallState(
            M365InstallKind.Installed, "fake-module-path", MsalRuntimePins.Version, Verified: true));

    internal M365BackendInstallState State { get; set; } = new(M365InstallKind.Installed, "fake-module-path",
        MsalRuntimePins.Version, Verified: true);

    internal int AcquireCalls { get; private set; }
    internal int CheckCalls { get; private set; }
    internal int InstallCalls { get; private set; }
    internal Action<string>? LastNotice { get; private set; }
    internal bool Disposed { get; private set; }
    internal Func<CancellationToken, ValueTask<M365BrokerResult<MsalRuntimeModule>>>? Acquire { get; set; }
    internal Func<CancellationToken, ValueTask<M365BrokerResult<MsalRuntimeModule>>>? Check { get; set; }
    internal Action? BeforeAcquire { get; set; }
    internal bool ThrowWhenDisposed { get; set; }

    public M365BackendInstallState GetInstallState() => State;

    public M365BackendInstallState VerifyInstalled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return State;
    }

    public ValueTask<M365BrokerResult<MsalRuntimeModule>> AcquireModuleAsync(CancellationToken cancellationToken)
    {
        AcquireCalls++;
        BeforeAcquire?.Invoke();
        ObjectDisposedException.ThrowIf(ThrowWhenDisposed && Disposed, this);

        if (Acquire is { } acquire)
        {
            return acquire(cancellationToken);
        }

        return ValueTask.FromResult(ModuleResult);
    }

    public ValueTask<M365BrokerResult<MsalRuntimeModule>> CheckModuleAsync(CancellationToken cancellationToken)
    {
        CheckCalls++;
        BeforeAcquire?.Invoke();
        ObjectDisposedException.ThrowIf(ThrowWhenDisposed && Disposed, this);

        if (Check is { } check)
        {
            return check(cancellationToken);
        }

        return ValueTask.FromResult(ModuleResult);
    }

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallAsync(
        Action<string>? notice, CancellationToken cancellationToken)
    {
        InstallCalls++;
        LastNotice = notice;
        notice?.Invoke("fake notice");
        return ValueTask.FromResult(InstallResult);
    }

    public ValueTask<M365BrokerResult<M365BackendInstallState>> InstallInBackgroundAsync(
        Action<string>? notice, CancellationToken cancellationToken) => InstallAsync(notice, cancellationToken);

    public void Dispose() => Disposed = true;
}
