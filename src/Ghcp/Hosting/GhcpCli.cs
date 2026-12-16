using System.CommandLine;
using System.CommandLine.Parsing;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GhcProxyImport;
using Ghcp.Features.M365Command;
using Ghcp.Features.StartCommand;

namespace Ghcp.Hosting;

public static class GhcpCli
{
    public static async Task<int> InvokeAsync(string[] args)
    {
        var root = new RootCommand("ghcp - GitHub Copilot to OpenAI-compatible local proxy.");
        root.Subcommands.Add(StartCommand.Create());
        root.Subcommands.Add(AuthCommand.Create());
        root.Subcommands.Add(GhcProxyImportCommand.Create());
        root.Subcommands.Add(M365Command.Create());
        return await root.Parse(args).InvokeAsync();
    }
}
