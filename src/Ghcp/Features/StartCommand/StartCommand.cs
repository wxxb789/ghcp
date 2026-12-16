using System.CommandLine;
using System.Net.Sockets;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;

namespace Ghcp.Features.StartCommand;

public static class StartCommand
{
    public static Command Create()
    {
        var host = new Option<string>("--host")
        {
            Description = "Interface to bind (default 127.0.0.1).",
            DefaultValueFactory = _ => "127.0.0.1",
        };

        var port = new Option<int>("--port", "-p")
        {
            Description = "Port to bind (default 4141).",
            DefaultValueFactory = _ => 4141,
        };

        var githubToken = new Option<string?>("--github-token", "-g")
        {
            Description = "GitHub token for the Copilot token exchange.",
        };

        var githubApiBaseUrl = new Option<string?>("--github-api-base-url")
        {
            Description = "GitHub API base URL; https unless the host is loopback.",
        };

        var command = new Command("start", "Start the local proxy.");
        command.Options.Add(host);
        command.Options.Add(port);
        command.Options.Add(githubToken);
        command.Options.Add(githubApiBaseUrl);

        command.SetAction(parseResult => RunAsync(
            new StartCommandOptions(
                parseResult.GetValue(host)!,
                parseResult.GetValue(port),
                parseResult.GetValue(githubToken),
                parseResult.GetValue(githubApiBaseUrl))));

        return command;
    }

    public static bool TryResolve(
        StartCommandOptions requested,
        string? environmentToken,
        string? environmentApiBaseUrl,
        out GhcpRuntimeOptions? options,
        out string? error)
    {
        options = null;
        error = null;

        if (requested.Port is < 1 or > 65535)
        {
            error = "--port must be between 1 and 65535";
            return false;
        }

        if (string.IsNullOrWhiteSpace(requested.Host))
        {
            error = "--host must not be empty";
            return false;
        }

        string token = !string.IsNullOrWhiteSpace(requested.GitHubToken)
            ? requested.GitHubToken
            : environmentToken ?? string.Empty;

        if (string.IsNullOrWhiteSpace(token))
        {
            error = "no GitHub token: pass --github-token or set " + GhcpEnvironment.GitHubToken;
            return false;
        }

        string apiBase = requested.GitHubApiBaseUrl
            ?? environmentApiBaseUrl
            ?? GhcpApiBaseUrl.Default;

        if (!GhcpApiBaseUrl.TryCreate(apiBase, out Uri? apiBaseUri, out string? apiBaseError))
        {
            error = apiBaseError;
            return false;
        }

        options = new GhcpRuntimeOptions
        {
            Host = requested.Host,
            Port = requested.Port,
            GitHubToken = token,
            GitHubApiBaseUrl = apiBaseUri!,
        };

        return true;
    }

    // security.md "Network exposure": a non-loopback bind needs a warning that the Copilot quota is shared.
    public static void WriteExposureWarningIfNeeded(string host, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (!GhcpApiBaseUrl.IsLoopbackHost(host))
        {
            writer.WriteLine(
                $"ghcp: warning: binding {host} exposes the proxy to the network; every client that can reach it can spend the Copilot quota of the signed-in account.");
        }
    }

    private static async Task<int> RunAsync(StartCommandOptions requested)
    {
        if (!TryResolve(
                requested,
                Environment.GetEnvironmentVariable(GhcpEnvironment.GitHubToken),
                Environment.GetEnvironmentVariable(GhcpEnvironment.GitHubApiBaseUrl),
                out GhcpRuntimeOptions? options,
                out string? error))
        {
            Console.Error.WriteLine("ghcp: " + error);
            return 2;
        }

        GhcpRuntimeOptions resolved = options!;

        WriteExposureWarningIfNeeded(resolved.Host, Console.Error);

        try
        {
            WebApplication app = await GhcpApplication.CreateAsync(resolved, configureBuilder: null, CancellationToken.None);
            Console.Out.WriteLine($"ghcp listening on {GhcpApplication.BuildUrl(resolved.Host, resolved.Port)}");
            await app.RunAsync();
            return 0;
        }
        catch (CopilotTokenExchangeException ex)
        {
            Console.Error.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException or SocketException)
        {
            Console.Error.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
    }
}
