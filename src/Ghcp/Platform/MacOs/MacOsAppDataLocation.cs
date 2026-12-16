namespace Ghcp.Platform.MacOs;

public sealed class MacOsAppDataLocation : IAppDataLocation
{
    private readonly IPlatformEnvironment _environment;

    public MacOsAppDataLocation(IPlatformEnvironment environment)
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

        string home = AppDataPaths.RequireHomeDirectory(_environment);
        return Path.Combine(home, "Library", "Application Support", "ghcp");
    }

    public string GetGhcProxyDirectory() => AppDataPaths.ResolveGhcProxyDirectory(_environment);
}
