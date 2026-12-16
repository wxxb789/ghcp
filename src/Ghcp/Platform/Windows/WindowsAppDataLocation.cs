namespace Ghcp.Platform.Windows;

public sealed class WindowsAppDataLocation : IAppDataLocation
{
    private readonly IPlatformEnvironment _environment;

    public WindowsAppDataLocation(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _environment = environment;
    }

    public string GetAppDirectory()
    {
        if (AppDataPaths.ResolveOverride(_environment) is string overridden)
        {
            return overridden;
        }

        string? localAppData = _environment.GetVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = _environment.GetLocalAppDataDirectory();
        }

        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new AppDataLocationException("could not determine LOCALAPPDATA directory.");
        }

        return Path.Combine(localAppData.Trim(), "ghcp");
    }

    public string GetGhcProxyDirectory() => AppDataPaths.ResolveGhcProxyDirectory(_environment);
}
