namespace Ghcp.Platform.Linux;

public sealed class LinuxAppDataLocation : IAppDataLocation
{
    public const string XdgDataHomeVariable = "XDG_DATA_HOME";

    private readonly IPlatformEnvironment _environment;

    public LinuxAppDataLocation(IPlatformEnvironment environment)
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

        string? xdg = _environment.GetVariable(XdgDataHomeVariable);
        if (!string.IsNullOrWhiteSpace(xdg))
        {
            string trimmed = xdg.Trim();
            if (trimmed.StartsWith('/'))
            {
                return Path.Combine(trimmed, "ghcp");
            }
        }

        string home = _environment.GetHomeDirectory();
        if (string.IsNullOrWhiteSpace(home))
        {
            throw new AppDataLocationException("could not determine user home directory.");
        }

        return Path.Combine(home, ".local", "share", "ghcp");
    }

    public string GetGhcProxyDirectory() => AppDataPaths.ResolveGhcProxyDirectory(_environment);
}
