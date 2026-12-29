using System.Runtime.Versioning;
using Ghcp.Platform.Linux;
using Ghcp.Platform.MacOs;
using Ghcp.Platform.Unix;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ghcp.Platform;

public static class PlatformRegistration
{
    public static IServiceCollection AddGhcpApprovalConsole(IServiceCollection services, TextWriter? consoleError = null)
    {
        services.TryAddSingleton<IApprovalConsole>(provider =>
            new BclApprovalConsole(provider.GetRequiredService<TimeProvider>(), consoleError ?? BclApprovalConsole.StandardError));
        return services;
    }

    public static IServiceCollection AddGhcpPlatform(
        IServiceCollection services,
        IPlatformEnvironment? environment = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        IPlatformEnvironment resolvedEnvironment = environment ?? ProcessPlatformEnvironment.Instance;
        TimeProvider resolvedTime = timeProvider ?? TimeProvider.System;

        services.AddSingleton(resolvedEnvironment);
        services.AddSingleton(resolvedTime);

        IAppDataLocation appDataLocation;
        ICredentialProtector credentialProtector;
        IOwnerOnlyFileStore ownerOnlyFileStore;
        IExternalProcessLauncher externalProcessLauncher;
        IEditorInstallProbe editorInstallProbe;
        IProcessLiveness processLiveness;
        ICommandShellDetector commandShellDetector;

        if (OperatingSystem.IsWindows())
        {
            appDataLocation = new WindowsAppDataLocation(resolvedEnvironment);
            credentialProtector = new WindowsCredentialProtector();
            ownerOnlyFileStore = new WindowsOwnerOnlyFileStore(resolvedTime);
            externalProcessLauncher = new WindowsExternalProcessLauncher(resolvedTime);
            editorInstallProbe = new WindowsEditorInstallProbe(resolvedEnvironment);
            processLiveness = new WindowsProcessLiveness();
            commandShellDetector = new WindowsCommandShellDetector(resolvedEnvironment);
            AddWindowsM365(services, resolvedTime);
        }
        else if (OperatingSystem.IsMacOS())
        {
            appDataLocation = new MacOsAppDataLocation(resolvedEnvironment);
            credentialProtector = new UnixCredentialProtector();
            ownerOnlyFileStore = new UnixOwnerOnlyFileStore();
            externalProcessLauncher = new MacOsExternalProcessLauncher(resolvedEnvironment, resolvedTime);
            editorInstallProbe = new UnixEditorInstallProbe(resolvedEnvironment);
            processLiveness = new UnixProcessLiveness();
            commandShellDetector = new UnixCommandShellDetector(resolvedEnvironment);
            AddUnsupportedM365(services);
        }
        else if (OperatingSystem.IsLinux())
        {
            appDataLocation = new LinuxAppDataLocation(resolvedEnvironment);
            credentialProtector = new UnixCredentialProtector();
            ownerOnlyFileStore = new UnixOwnerOnlyFileStore();
            externalProcessLauncher = new LinuxExternalProcessLauncher(resolvedEnvironment, resolvedTime);
            editorInstallProbe = new UnixEditorInstallProbe(resolvedEnvironment);
            processLiveness = new UnixProcessLiveness();
            commandShellDetector = new UnixCommandShellDetector(resolvedEnvironment);
            AddUnsupportedM365(services);
        }
        else
        {
            throw new PlatformNotSupportedException("ghcp supports Windows, Linux, and macOS only.");
        }

        services.AddSingleton<IAppDataLocation>(appDataLocation);
        services.AddSingleton(credentialProtector);
        services.AddSingleton(ownerOnlyFileStore);
        services.AddSingleton(externalProcessLauncher);
        services.AddSingleton(editorInstallProbe);
        services.AddSingleton(processLiveness);
        services.AddSingleton(commandShellDetector);

#if GHCP_E2E_SEAMS
        // ui-e2e only, compiled out of release builds (see E2eM365TokenBroker): replace the platform
        // broker chain with deterministic fakes when the browser harness opts in.
        if (string.Equals(resolvedEnvironment.GetVariable(E2eM365CatalogHandler.SwitchVariable), "1", StringComparison.Ordinal))
        {
            services.RemoveAll<IM365TokenBroker>();
            services.AddSingleton<IM365TokenBroker>(_ => new E2eM365TokenBroker("winrt", serving: false, resolvedTime));
            services.AddSingleton<IM365TokenBroker>(_ => new E2eM365TokenBroker("msal", serving: true, resolvedTime));
        }
#endif

        return services;
    }

    [SupportedOSPlatform("windows")]
    private static void AddWindowsM365(IServiceCollection services, TimeProvider time)
    {
        services.AddSingleton<IM365TokenBroker>(_ => new WinRtM365TokenBroker(time));
        services.AddSingleton<IM365TokenBroker>(provider =>
            provider.GetService<MsalRuntimeM365TokenBroker>()
            ?? new MsalRuntimeM365TokenBroker(
                provider.GetRequiredService<IAppDataLocation>(),
                () => provider.GetRequiredService<MsalRuntimeHttpClient>()(),
                time));
    }

    private static void AddUnsupportedM365(IServiceCollection services)
    {
        const string cause = "M365 requires the Windows token broker";
        services.AddSingleton<IM365TokenBroker>(_ => new UnsupportedM365TokenBroker("winrt", cause));
        services.AddSingleton<IM365TokenBroker>(_ => new UnsupportedM365TokenBroker("msal", cause));
    }
}
