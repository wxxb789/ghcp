namespace Ghcp.Platform;

public static class AppDataPaths
{
    public const string HomeOverrideVariable = "GHCP_HOME";

    public static string? ResolveOverride(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? raw = environment.GetVariable(HomeOverrideVariable);

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();

        if (!Path.IsPathFullyQualified(trimmed))
        {
            throw new AppDataLocationException(
                $"{HomeOverrideVariable} must be an absolute path, received \"{trimmed}\".");
        }

        return trimmed;
    }

    public static string ResolveGhcProxyDirectory(IPlatformEnvironment environment)
    {
        string home = RequireHomeDirectory(environment);
        return Path.Combine(home, ".local", "share", "ghc-proxy");
    }

    public static string RequireHomeDirectory(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string home = environment.GetHomeDirectory();

        if (string.IsNullOrWhiteSpace(home))
        {
            throw new AppDataLocationException("could not determine user home directory.");
        }

        return home;
    }
}
