namespace Ghcp.Features.ClaudeCodeLaunchLine;

internal static class ClaudeCodeEscaping
{
    internal static string PowerShell(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    internal static string Cmd(string value) => value.Replace("\"", "\"\"", StringComparison.Ordinal);
}
