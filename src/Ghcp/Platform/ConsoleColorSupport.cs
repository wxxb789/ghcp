namespace Ghcp.Platform;

/// <summary>
/// consola 3.4.2 `isColorSupported` (consola.DXBYu-KD.mjs:8-14): NO_COLOR/--no-color disables,
/// FORCE_COLOR/--color forces, otherwise Windows without a dumb TERM, a TTY with a TERM, or a
/// recognized CI wins. The Windows term is a platform value; the environment is read through the seam.
/// </summary>
public static class ConsoleColorSupport
{
    public static bool IsColorSupported(IPlatformEnvironment environment, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(arguments);

        bool disabled = Has(environment, "NO_COLOR") || Contains(arguments, "--no-color");
        bool forced = Has(environment, "FORCE_COLOR") || Contains(arguments, "--color");

        if (disabled)
        {
            return false;
        }

        if (forced)
        {
            return true;
        }

        string? term = environment.GetVariable("TERM");
        bool dumbTerminal = string.Equals(term, "dumb", StringComparison.Ordinal);

        if (environment.IsWindowsHost && !dumbTerminal)
        {
            return true;
        }

        if (environment.IsStandardOutputTerminal && !string.IsNullOrEmpty(term) && !dumbTerminal)
        {
            return true;
        }

        return Has(environment, "CI")
            && (Has(environment, "GITHUB_ACTIONS") || Has(environment, "GITLAB_CI") || Has(environment, "CIRCLECI"));
    }

    private static bool Has(IPlatformEnvironment environment, string name) =>
        environment.GetVariable(name) is not null;

    private static bool Contains(IReadOnlyList<string> arguments, string value)
    {
        foreach (string argument in arguments)
        {
            if (string.Equals(argument, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
