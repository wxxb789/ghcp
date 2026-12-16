using Ghcp.Platform.Linux;
using Ghcp.Platform.MacOs;
using Ghcp.Platform.Unix;
using Ghcp.Platform.Windows;

namespace Ghcp.Platform;

public static class PlatformRegistration
{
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

        if (OperatingSystem.IsWindows())
        {
            appDataLocation = new WindowsAppDataLocation(resolvedEnvironment);
            credentialProtector = new WindowsCredentialProtector();
            ownerOnlyFileStore = new WindowsOwnerOnlyFileStore(resolvedTime);
            externalProcessLauncher = new WindowsExternalProcessLauncher(resolvedEnvironment, resolvedTime);
            editorInstallProbe = new WindowsEditorInstallProbe(resolvedEnvironment);
        }
        else if (OperatingSystem.IsMacOS())
        {
            appDataLocation = new MacOsAppDataLocation(resolvedEnvironment);
            credentialProtector = new UnixCredentialProtector();
            ownerOnlyFileStore = new UnixOwnerOnlyFileStore();
            externalProcessLauncher = new MacOsExternalProcessLauncher(resolvedEnvironment, resolvedTime);
            editorInstallProbe = new UnixEditorInstallProbe(resolvedEnvironment);
        }
        else if (OperatingSystem.IsLinux())
        {
            appDataLocation = new LinuxAppDataLocation(resolvedEnvironment);
            credentialProtector = new UnixCredentialProtector();
            ownerOnlyFileStore = new UnixOwnerOnlyFileStore();
            externalProcessLauncher = new LinuxExternalProcessLauncher(resolvedEnvironment, resolvedTime);
            editorInstallProbe = new UnixEditorInstallProbe(resolvedEnvironment);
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

        return services;
    }
}
