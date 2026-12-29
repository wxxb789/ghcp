using System.CommandLine;
using System.CommandLine.Parsing;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.CheckUsageCommand;
using Ghcp.Features.DebugCommand;
using Ghcp.Features.GhcProxyImport;
using Ghcp.Features.M365Command;
using Ghcp.Features.SelfcheckCommand;
using Ghcp.Features.StartCommand;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.Hosting;

public static class GhcpCli
{
    public static readonly TimeSpan ProcessTerminationTimeout = TimeSpan.FromSeconds(35);

    public static Task<int> InvokeAsync(string[] args) =>
        InvokeCoreAsync(args, Console.Out, Console.Error, approvalError: null);

    /// <summary>
    /// The one place that maps every parse or usage error to exit 2 (delta cli-usage-exit);
    /// System.CommandLine's messages stay on stderr. A caller that supplies an error writer also
    /// owns the approval prompt: it captures the prompt, so nothing reaches the real stderr.
    /// </summary>
    public static Task<int> InvokeAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        IPlatformEnvironment? environment = null,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        Action<IServiceCollection>? configureServices = null,
        TextReader? consoleIn = null,
        ICommandShellDetector? commandShellDetectorOverride = null) =>
        InvokeCoreAsync(args, output, error, error, environment, configureSocketsHandler, configureServices,
            consoleIn, commandShellDetectorOverride);

    private static async Task<int> InvokeCoreAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        TextWriter? approvalError,
        IPlatformEnvironment? environment = null,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        Action<IServiceCollection>? configureServices = null,
        TextReader? consoleIn = null,
        ICommandShellDetector? commandShellDetectorOverride = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        IPlatformEnvironment resolvedEnvironment = environment ?? ProcessPlatformEnvironment.Instance;

        var root = new RootCommand("ghcp - GitHub Copilot to OpenAI-compatible local proxy.");
        root.Subcommands.Add(StartCommand.Create(
            output, error, resolvedEnvironment, configureSocketsHandler, approvalError: approvalError,
            consoleIn: consoleIn, commandShellDetectorOverride: commandShellDetectorOverride));
        root.Subcommands.Add(AuthCommand.Create(output, error, resolvedEnvironment, configureSocketsHandler));
        root.Subcommands.Add(CheckUsageCommand.Create(output, error, resolvedEnvironment, configureSocketsHandler));
        root.Subcommands.Add(GhcProxyImportCommand.Create(output, error, resolvedEnvironment));
        root.Subcommands.Add(DebugCommand.Create(
            output, error, resolvedEnvironment, timeProvider: null, configureServices));
        root.Subcommands.Add(SelfcheckCommand.Create(
            output, error, resolvedEnvironment, timeProvider: null, configureServices));
        root.Subcommands.Add(M365Command.Create(
            output: output, error: error, environment: resolvedEnvironment,
            configureSocketsHandler: configureSocketsHandler, configureServices: configureServices));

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
