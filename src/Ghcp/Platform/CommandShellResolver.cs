namespace Ghcp.Platform;

internal static class CommandShellResolver
{
    private static readonly string[] WindowsHints = ["CODEX_SHELL", "npm_config_script_shell", "SHELL", "ComSpec"];

    internal static CommandShell? Normalize(string? raw)
    {
        ReadOnlySpan<char> name = raw.AsSpan();
        name = name[(name.LastIndexOfAny('/', '\\') + 1)..];
        if (name.Length > 4 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        Span<char> normalized = stackalloc char["powershell".Length];
        int length = name.ToLowerInvariant(normalized);
        return length < 0 ? null : normalized[..length] switch
        {
            "bash" => CommandShell.Bash,
            "zsh" => CommandShell.Zsh,
            "fish" => CommandShell.Fish,
            "pwsh" or "powershell" => CommandShell.PowerShell,
            "cmd" => CommandShell.Cmd,
            "sh" => CommandShell.Sh,
            _ => null,
        };
    }

    internal static CommandShell Resolve(
        bool isWindows,
        Func<string, string?> getEnvironmentVariable,
        Func<string?>? getParentProcessName)
    {
        if (!isWindows)
        {
            CommandShell? shell = Normalize(getEnvironmentVariable("SHELL"));
            return shell is CommandShell.Bash or CommandShell.Zsh or CommandShell.Fish ? shell.Value : CommandShell.Sh;
        }

        if (!string.IsNullOrEmpty(getEnvironmentVariable("PSModulePath")) ||
            !string.IsNullOrEmpty(getEnvironmentVariable("PSExecutionPolicyPreference")) ||
            !string.IsNullOrEmpty(getEnvironmentVariable("POWERSHELL_DISTRIBUTION_CHANNEL")))
        {
            return CommandShell.PowerShell;
        }

        foreach (string hint in WindowsHints)
        {
            if (Normalize(getEnvironmentVariable(hint)) is { } shell)
            {
                return shell;
            }
        }

        return Normalize(getParentProcessName?.Invoke()) ?? CommandShell.Cmd;
    }
}
