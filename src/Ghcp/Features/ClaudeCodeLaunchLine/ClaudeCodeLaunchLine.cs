using System.Text;
using Ghcp.Platform;

namespace Ghcp.Features.ClaudeCodeLaunchLine;

public static class ClaudeCodeLaunchLine
{
    public static string Build(
        CommandShell shell,
        string serverUrl,
        string selectedModel,
        string selectedSmallModel,
        string commandToRun = "claude")
    {
        string separator = shell switch
        {
            CommandShell.Cmd => " & ",
            CommandShell.Fish or CommandShell.PowerShell => "; ",
            _ => " ",
        };
        var line = new StringBuilder();
        if (shell is not (CommandShell.Cmd or CommandShell.Fish or CommandShell.PowerShell))
        {
            line.Append("export ");
        }

        AppendSetting(line, shell, "ANTHROPIC_BASE_URL", serverUrl);
        AppendSetting(line.Append(separator), shell, "ANTHROPIC_AUTH_TOKEN", "dummy");
        AppendSetting(line.Append(separator), shell, "ANTHROPIC_MODEL", selectedModel);
        AppendSetting(line.Append(separator), shell, "ANTHROPIC_DEFAULT_SONNET_MODEL", selectedModel);
        AppendSetting(line.Append(separator), shell, "ANTHROPIC_DEFAULT_HAIKU_MODEL", selectedSmallModel);
        AppendSetting(line.Append(separator), shell, "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "1");
        if (commandToRun.Length != 0)
        {
            line.Append(shell == CommandShell.Cmd ? " & " : " && ").Append(commandToRun);
        }

        return line.ToString();
    }

    private static void AppendSetting(StringBuilder line, CommandShell shell, string key, string value)
    {
        switch (shell)
        {
            case CommandShell.Fish:
                line.Append("set -gx ").Append(key).Append(' ').Append(value);
                break;
            case CommandShell.PowerShell:
                line.Append("$env:").Append(key).Append(" = '").Append(ClaudeCodeEscaping.PowerShell(value)).Append('\'');
                break;
            case CommandShell.Cmd:
                line.Append("set \"").Append(key).Append('=').Append(ClaudeCodeEscaping.Cmd(value)).Append('"');
                break;
            default:
                line.Append(key).Append('=').Append(value);
                break;
        }
    }
}
