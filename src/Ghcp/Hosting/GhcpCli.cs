using System.CommandLine;
using System.CommandLine.Parsing;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.CheckUsageCommand;
using Ghcp.Features.GhcProxyImport;
using Ghcp.Features.StartCommand;

namespace Ghcp.Hosting;

public static class GhcpCli
{
    /// <summary>System.CommandLine's own termination must never cut the 30 s drain short.</summary>
    public static readonly TimeSpan ProcessTerminationTimeout = TimeSpan.FromSeconds(35);

    public static Task<int> InvokeAsync(string[] args) =>
        InvokeAsync(args, Console.Out, Console.Error, Ghcp.Platform.ProcessPlatformEnvironment.Instance);

    /// <summary>
    /// The one place that maps every parse or usage error to exit 2 (delta cli-usage-exit);
    /// System.CommandLine's messages stay on stderr.
    /// </summary>
    public static async Task<int> InvokeAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        Ghcp.Platform.IPlatformEnvironment? environment = null,
        Action<SocketsHttpHandler>? configureSocketsHandler = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        Ghcp.Platform.IPlatformEnvironment resolvedEnvironment =
            environment ?? Ghcp.Platform.ProcessPlatformEnvironment.Instance;

        var root = new RootCommand("ghcp - GitHub Copilot to OpenAI-compatible local proxy.");
        root.Subcommands.Add(StartCommand.Create(output, error, resolvedEnvironment, configureSocketsHandler));
        root.Subcommands.Add(AuthCommand.Create(output, error, resolvedEnvironment, configureSocketsHandler));
        root.Subcommands.Add(CheckUsageCommand.Create(output, error, resolvedEnvironment, configureSocketsHandler));
        root.Subcommands.Add(GhcProxyImportCommand.Create(output, error, resolvedEnvironment));

        ParseResult parseResult = root.Parse(args);
        if (parseResult.Errors.Count > 0)
        {
            foreach (ParseError parseError in parseResult.Errors)
            {
                error.WriteLine(parseError.Message);
            }

            return 2;
        }

        var configuration = new InvocationConfiguration
        {
            Output = output,
            Error = error,
            ProcessTerminationTimeout = ProcessTerminationTimeout,
        };

        return await parseResult.InvokeAsync(configuration);
    }
}
