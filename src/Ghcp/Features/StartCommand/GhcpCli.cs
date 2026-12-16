using System.CommandLine;
using System.CommandLine.Parsing;

namespace Ghcp.Features.StartCommand;

public static class GhcpCli
{
    public static async Task<int> InvokeAsync(string[] args)
    {
        var root = new RootCommand("ghcp - GitHub Copilot to OpenAI-compatible local proxy.");
        root.Subcommands.Add(StartCommand.Create());
        return await root.Parse(args).InvokeAsync();
    }
}
