using System.CommandLine;
using System.Net.Sockets;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Hosting;
using Ghcp.Platform;

namespace Ghcp.Features.StartCommand;

public static class StartCommand
{
    public static Command Create()
    {
        var host = new Option<string>("--host")
        {
            Description = $"Interface to bind (default {GhcpRuntimeOptions.DefaultHost}).",
            DefaultValueFactory = _ => GhcpRuntimeOptions.DefaultHost,
        };

        var port = new Option<int>("--port", "-p")
        {
            Description = $"Port to bind (default {GhcpRuntimeOptions.DefaultPort}).",
            DefaultValueFactory = _ => GhcpRuntimeOptions.DefaultPort,
        };

        var githubToken = new Option<string?>("--github-token", "-g")
        {
            Description = "GitHub token for the Copilot token exchange.",
        };

        var githubApiBaseUrl = new Option<string?>("--github-api-base-url")
        {
            Description = "GitHub API base URL; https unless the host is loopback.",
        };

        var githubBaseUrl = new Option<string?>("--github-base-url")
        {
            Description = "GitHub web base URL for device flow; https unless the host is loopback.",
        };

        var accountType = new Option<string?>("--account-type", "-a")
        {
            Description = "Copilot account type fallback: individual, business, or enterprise.",
            DefaultValueFactory = _ => "individual",
        };

        var showToken = new Option<bool>("--show-token")
        {
            Description = "Print GitHub and Copilot tokens to the console (unsafe for shared terminals).",
        };

        var openBrowser = new Option<bool>("--open-browser")
        {
            Description = "Open the verification URL in the default browser if device flow runs.",
        };

        var command = new Command("start", "Start the local proxy.");
        command.Options.Add(host);
        command.Options.Add(port);
        command.Options.Add(githubToken);
        command.Options.Add(githubApiBaseUrl);
        command.Options.Add(githubBaseUrl);
        command.Options.Add(accountType);
        command.Options.Add(showToken);
        command.Options.Add(openBrowser);

        command.SetAction((parseResult, cancellationToken) => RunAsync(
            new StartCommandOptions(
                parseResult.GetValue(host)!,
                parseResult.GetValue(port),
                parseResult.GetValue(githubToken),
                parseResult.GetValue(githubApiBaseUrl),
                parseResult.GetValue(githubBaseUrl),
                parseResult.GetValue(accountType),
                parseResult.GetValue(showToken),
                parseResult.GetValue(openBrowser)),
            ProcessPlatformEnvironment.Instance,
            TimeProvider.System,
            Console.Out,
            Console.Error,
            cancellationToken));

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

        if (!TryValidateSettings(
                requested,
                environmentApiBaseUrl,
                environmentBaseUrl: null,
                out Uri? apiBaseUri,
                out _,
                out error))
        {
            return false;
        }

        string token = !string.IsNullOrWhiteSpace(requested.GitHubToken)
            ? requested.GitHubToken.Trim()
            : (environmentToken ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(token))
        {
            error = "no GitHub token: pass --github-token or set " + GhcpEnvironment.GitHubToken;
            return false;
        }

        options = new GhcpRuntimeOptions
        {
            Host = requested.Host,
            Port = requested.Port,
            GitHubToken = token,
            GitHubApiBaseUrl = apiBaseUri!,
            AccountType = requested.AccountType ?? "individual",
            ShowToken = requested.ShowToken,
        };

        return true;
    }

    public static bool TryValidateSettings(
        StartCommandOptions requested,
        string? environmentApiBaseUrl,
        string? environmentBaseUrl,
        out Uri? apiBaseUri,
        out Uri? githubBaseUri,
        out string? error)
    {
        apiBaseUri = null;
        githubBaseUri = null;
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

        string apiBase = requested.GitHubApiBaseUrl
            ?? environmentApiBaseUrl
            ?? GhcpApiBaseUrl.Default;

        if (!GhcpApiBaseUrl.TryCreate(apiBase, out apiBaseUri, out error))
        {
            return false;
        }

        string baseUrl = requested.GitHubBaseUrl
            ?? environmentBaseUrl
            ?? GhcpApiBaseUrl.DefaultGitHubBase;

        if (!GhcpApiBaseUrl.TryCreateGitHubBase(baseUrl, out githubBaseUri, out error))
        {
            return false;
        }

        return true;
    }

    public static async Task<ResolvedStartOrigin> ResolveOriginAsync(
        StartCommandOptions requested,
        IPlatformEnvironment environment,
        Uri githubBaseUrl,
        Uri githubApiBaseUrl,
        IAppDataLocation appDataLocation,
        GitHubTokenStore.GitHubTokenStore tokenStore,
        GitHubDeviceFlowClient deviceFlow,
        bool allowDeviceFlow,
        TextWriter consoleOut,
        TextWriter consoleError,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(appDataLocation);
        ArgumentNullException.ThrowIfNull(tokenStore);
        ArgumentNullException.ThrowIfNull(deviceFlow);
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(consoleError);

        if (!string.IsNullOrWhiteSpace(requested.GitHubToken))
        {
            string flagToken = requested.GitHubToken.Trim();
            if (requested.ShowToken)
            {
                consoleOut.WriteLine($"GitHub token: {flagToken}");
            }

            return new ResolvedStartOrigin(GitHubTokenOriginKind.Flag, flagToken);
        }

        string? envToken = environment.GetVariable(GhcpEnvironment.GitHubToken);
        if (!string.IsNullOrWhiteSpace(envToken))
        {
            string trimmedEnvToken = envToken.Trim();
            if (requested.ShowToken)
            {
                consoleOut.WriteLine($"GitHub token: {trimmedEnvToken}");
            }

            return new ResolvedStartOrigin(GitHubTokenOriginKind.Environment, trimmedEnvToken);
        }

        string credentialsPath = GitHubTokenStore.GitHubTokenStore.CredentialsPath(appDataLocation.GetAppDirectory());
        GitHubStoredCredential? stored = await tokenStore.ReadActiveAsync(
            credentialsPath,
            warning => consoleError.WriteLine("ghcp: warning: " + warning),
            cancellationToken);

        if (stored is not null)
        {
            if (!string.IsNullOrEmpty(stored.GheDomain))
            {
                throw new InvalidOperationException("GHE accounts need Goal 0013.");
            }

            try
            {
                await deviceFlow.GetUserAsync(githubApiBaseUrl, stored.GitHubToken, cancellationToken);
                if (requested.ShowToken)
                {
                    consoleOut.WriteLine($"GitHub token: {stored.GitHubToken}");
                }

                return new ResolvedStartOrigin(GitHubTokenOriginKind.Store, stored.GitHubToken);
            }
            catch (GitHubDeviceFlowException ex) when (ex.IsAuthError)
            {
                consoleError.WriteLine("ghcp: warning: stored GitHub token was rejected; starting device authorization.");
            }
        }

        if (!allowDeviceFlow)
        {
            throw new StartOriginUsageException(
                "no GitHub token: pass --github-token, set " + GhcpEnvironment.GitHubToken + ", or run `ghcp auth`");
        }

        (string authorizedToken, _) = await deviceFlow.AuthorizeAsync(
            githubBaseUrl,
            githubApiBaseUrl,
            requested.OpenBrowser,
            requested.ShowToken,
            consoleOut,
            consoleError,
            cancellationToken);

        await tokenStore.SaveAccountAsync(
            credentialsPath,
            accountName: stored?.AccountName,
            authorizedToken,
            gheDomain: null,
            warning => consoleError.WriteLine("ghcp: warning: " + warning),
            cancellationToken);

        return new ResolvedStartOrigin(GitHubTokenOriginKind.Store, authorizedToken);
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

    private static async Task<int> RunAsync(
        StartCommandOptions requested,
        ProcessPlatformEnvironment environment,
        TimeProvider timeProvider,
        TextWriter consoleOut,
        TextWriter consoleError,
        CancellationToken cancellationToken)
    {
        if (!TryValidateSettings(
                requested,
                environment.GetVariable(GhcpEnvironment.GitHubApiBaseUrl),
                environment.GetVariable(GhcpEnvironment.GitHubBaseUrl),
                out Uri? apiBaseUri,
                out Uri? githubBaseUri,
                out string? error))
        {
            consoleError.WriteLine("ghcp: " + error);
            return 2;
        }

        WriteExposureWarningIfNeeded(requested.Host, consoleError);

        var bootstrapServices = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(bootstrapServices, environment, timeProvider);
        CopilotHttpClientSetup.AddGitHubClient(bootstrapServices, primaryHandlerFactory: null);
        bootstrapServices.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        bootstrapServices.AddSingleton<GitHubTokenStore.GitHubTokenStore>();
        bootstrapServices.AddSingleton<GitHubDeviceFlowClient>();

        try
        {
            ResolvedStartOrigin origin;
            await using (ServiceProvider provider = bootstrapServices.BuildServiceProvider())
            {
                origin = await ResolveOriginAsync(
                    requested,
                    environment,
                    githubBaseUri!,
                    apiBaseUri!,
                    provider.GetRequiredService<IAppDataLocation>(),
                    provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>(),
                    provider.GetRequiredService<GitHubDeviceFlowClient>(),
                    allowDeviceFlow: true,
                    consoleOut,
                    consoleError,
                    cancellationToken);
            }

            var resolved = new GhcpRuntimeOptions
            {
                Host = requested.Host,
                Port = requested.Port,
                GitHubToken = origin.GitHubToken,
                GitHubApiBaseUrl = apiBaseUri!,
                AccountType = requested.AccountType ?? "individual",
                ShowToken = requested.ShowToken,
                TimeProvider = timeProvider,
                ConsoleOut = consoleOut,
                ConsoleError = consoleError,
            };

            await using WebApplication app = await GhcpApplication.CreateAsync(resolved, configureBuilder: null, cancellationToken);
            consoleOut.WriteLine($"ghcp listening on {GhcpApplication.BuildUrl(resolved.Host, resolved.Port)}");
            await app.RunAsync(cancellationToken);
            return 0;
        }
        catch (Exception ex) when (ex is AppDataLocationException or StartOriginUsageException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }
        catch (Exception ex)
            when (ex is CopilotTokenExchangeException or GitHubDeviceFlowException or GitHubTokenStoreException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or SocketException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
    }
}
