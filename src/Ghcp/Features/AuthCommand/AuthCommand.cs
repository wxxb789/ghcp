using System.CommandLine;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;

namespace Ghcp.Features.AuthCommand;

public static class AuthCommand
{
    public static Command Create()
    {
        var account = new Option<string?>("--account")
        {
            Description = "Named account to store in credentials.json.",
        };

        var showToken = new Option<bool>("--show-token")
        {
            Description = "Print the GitHub token to the console (unsafe for shared terminals).",
        };

        var openBrowser = new Option<bool>("--open-browser")
        {
            Description = "Open the verification URL in the default browser.",
        };

        var githubBaseUrl = new Option<string?>("--github-base-url")
        {
            Description = "GitHub web base URL; https unless the host is loopback.",
        };

        var githubApiBaseUrl = new Option<string?>("--github-api-base-url")
        {
            Description = "GitHub API base URL; https unless the host is loopback.",
        };

        var command = new Command("auth", "Authenticate with GitHub via device flow and save credentials.");
        command.Options.Add(account);
        command.Options.Add(showToken);
        command.Options.Add(openBrowser);
        command.Options.Add(githubBaseUrl);
        command.Options.Add(githubApiBaseUrl);

        command.SetAction((parseResult, cancellationToken) => RunAsync(
            new AuthCommandOptions(
                parseResult.GetValue(account),
                parseResult.GetValue(showToken),
                parseResult.GetValue(openBrowser),
                parseResult.GetValue(githubBaseUrl),
                parseResult.GetValue(githubApiBaseUrl)),
            ProcessPlatformEnvironment.Instance,
            TimeProvider.System,
            Console.Out,
            Console.Error,
            primaryHandlerFactory: null,
            processLauncherOverride: null,
            loggerFactoryOverride: null,
            cancellationToken));

        return command;
    }

    public static async Task<int> RunAsync(
        AuthCommandOptions requested,
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        TextWriter consoleOut,
        TextWriter consoleError,
        Func<HttpMessageHandler>? primaryHandlerFactory = null,
        IExternalProcessLauncher? processLauncherOverride = null,
        ILoggerFactory? loggerFactoryOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(consoleOut);
        ArgumentNullException.ThrowIfNull(consoleError);

        string? normalizedAccount = null;
        if (requested.Account is not null)
        {
            if (!GitHubAccountName.TryNormalize(requested.Account, out string valid, out string? nameError))
            {
                consoleError.WriteLine("ghcp: " + nameError);
                return 2;
            }

            normalizedAccount = valid;
        }

        string baseUrlText = requested.GitHubBaseUrl
            ?? environment.GetVariable(GhcpEnvironment.GitHubBaseUrl)
            ?? GhcpApiBaseUrl.DefaultGitHubBase;

        if (!GhcpApiBaseUrl.TryCreateGitHubBase(baseUrlText, out Uri? githubBaseUri, out string? baseError))
        {
            consoleError.WriteLine("ghcp: " + baseError);
            return 2;
        }

        string apiBaseText = requested.GitHubApiBaseUrl
            ?? environment.GetVariable(GhcpEnvironment.GitHubApiBaseUrl)
            ?? GhcpApiBaseUrl.Default;

        if (!GhcpApiBaseUrl.TryCreate(apiBaseText, out Uri? githubApiBaseUri, out string? apiError))
        {
            consoleError.WriteLine("ghcp: " + apiError);
            return 2;
        }

        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, timeProvider);
        if (processLauncherOverride is not null)
        {
            services.AddSingleton(processLauncherOverride);
        }

        CopilotHttpClientSetup.AddGitHubClient(services, primaryHandlerFactory);
        if (loggerFactoryOverride is not null)
        {
            services.AddSingleton(loggerFactoryOverride);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        }
        else
        {
            services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        }

        services.AddSingleton<GitHubTokenStore.GitHubTokenStore>();
        services.AddSingleton<GitHubDeviceFlowClient>();

        await using ServiceProvider provider = services.BuildServiceProvider();

        string credentialsPath;
        try
        {
            IAppDataLocation location = provider.GetRequiredService<IAppDataLocation>();
            credentialsPath = GitHubTokenStore.GitHubTokenStore.CredentialsPath(location.GetAppDirectory());
        }
        catch (AppDataLocationException ex)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 2;
        }

        GitHubDeviceFlowClient deviceFlow = provider.GetRequiredService<GitHubDeviceFlowClient>();
        GitHubTokenStore.GitHubTokenStore store = provider.GetRequiredService<GitHubTokenStore.GitHubTokenStore>();

        try
        {
            (string token, GitHubUserIdentity identity) = await deviceFlow.AuthorizeAsync(
                githubBaseUri!,
                githubApiBaseUri!,
                requested.OpenBrowser,
                requested.ShowToken,
                consoleOut,
                consoleError,
                cancellationToken);

            await store.SaveAccountAsync(
                credentialsPath,
                normalizedAccount,
                token,
                gheDomain: null,
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                cancellationToken);

            string label = normalizedAccount is null
                ? $"GitHub credential for {identity.Login} written to credentials.json."
                : $"GitHub credential for account \"{normalizedAccount}\" ({identity.Login}) written to credentials.json.";
            consoleOut.WriteLine(label);
            return 0;
        }
        catch (Exception ex) when (ex is GitHubDeviceFlowException or GitHubTokenStoreException or IOException or UnauthorizedAccessException)
        {
            consoleError.WriteLine("ghcp: " + ex.Message);
            return 1;
        }
    }
}
