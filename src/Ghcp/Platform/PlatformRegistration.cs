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

        if (OperatingSystem.IsWindows())
        {
            var appData = new WindowsAppDataLocation(resolvedEnvironment);
            var fileStore = new WindowsOwnerOnlyFileStore(resolvedTime);
            services.AddSingleton<IAppDataLocation>(appData);
            services.AddSingleton<ICredentialProtector, WindowsCredentialProtector>();
            services.AddSingleton<IOwnerOnlyFileStore>(fileStore);
            services.AddSingleton<IExternalProcessLauncher, WindowsExternalProcessLauncher>();
        }
        else if (OperatingSystem.IsMacOS())
        {
            var appData = new MacOsAppDataLocation(resolvedEnvironment);
            var fileStore = new UnixOwnerOnlyFileStore();
            services.AddSingleton<IAppDataLocation>(appData);
            services.AddSingleton<ICredentialProtector, UnixCredentialProtector>();
            services.AddSingleton<IOwnerOnlyFileStore>(fileStore);
            services.AddSingleton<IExternalProcessLauncher, MacOsExternalProcessLauncher>();
        }
        else if (OperatingSystem.IsLinux())
        {
            var appData = new LinuxAppDataLocation(resolvedEnvironment);
            var fileStore = new UnixOwnerOnlyFileStore();
            services.AddSingleton<IAppDataLocation>(appData);
            services.AddSingleton<ICredentialProtector, UnixCredentialProtector>();
            services.AddSingleton<IOwnerOnlyFileStore>(fileStore);
            services.AddSingleton<IExternalProcessLauncher, LinuxExternalProcessLauncher>();
        }
        else
        {
            throw new PlatformNotSupportedException("ghcp supports Windows, Linux, and macOS only.");
        }

        return services;
    }
}
