using System.CommandLine;
using System.Net;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamProxyFromEnv;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Credential = Ghcp.Features.M365BrokerCredential.M365BrokerCredential;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;

namespace Ghcp.Features.M365Command;

public static class M365Command
{
    public static Command Create(
        Func<M365BrokerOptions, Credential>? credentialFactory = null,
        TextWriter? output = null,
        TextWriter? error = null,
        IPlatformEnvironment? environment = null,
        Action<SocketsHttpHandler>? configureSocketsHandler = null,
        Action<IServiceCollection>? configureServices = null)
    {
        IPlatformEnvironment resolvedEnvironment = environment ?? ProcessPlatformEnvironment.Instance;
        var command = new Command("m365", "Inspect or sign in to the Microsoft 365 token broker.");
        Add("status", "Show availability and install state.", acceptsAccount: false, acceptsBackends: true);
        Add("accounts", "List broker accounts.", acceptsAccount: true, acceptsBackends: true);
        Add("token", "Acquire a token silently and report its expiry.", acceptsAccount: true, acceptsBackends: true);
        Add("login", "Sign in interactively and report token expiry.", acceptsAccount: true, acceptsBackends: true);
        Add("install", "Download and verify the msal runtime.", acceptsAccount: false, acceptsBackends: false);
        return command;

        void Add(string name, string description, bool acceptsAccount, bool acceptsBackends)
        {
            var action = new Command(name, description);
            var authBackends = new Option<string?>("--auth-backends") { Description = "Ordered comma-separated broker names." };
            var account = new Option<string?>("--account") { Description = "Account username or home account ID." };
            var mscAuthAccount = new Option<string?>("--msc-auth-account") { Description = "Explicit M365 broker account selector." };
            var json = new Option<bool>("--json") { Description = "Write JSON output." };
            if (acceptsBackends)
            {
                action.Options.Add(authBackends);
            }

            action.Options.Add(json);
            if (acceptsAccount)
            {
                action.Options.Add(account);
                action.Options.Add(mscAuthAccount);
            }

            action.SetAction(async (parsed, ct) =>
            {
                string? authBackendsFlag = acceptsBackends ? parsed.GetValue(authBackends) : null;
                string? accountFlag = acceptsAccount ? parsed.GetValue(account) : null;
                string? mscAuthAccountFlag = acceptsAccount ? parsed.GetValue(mscAuthAccount) : null;

                M365BrokerOptions Compose(M365Config? config)
                {
                    IReadOnlyList<string> backends = authBackendsFlag?.Split(',')
                        ?? config?.AuthBackends
                        ?? M365BrokerOptions.Default.AuthBackends;
                    return new M365BrokerOptions(
                        backends,
                        mscAuthAccountFlag,
                        accountFlag ?? config?.Account,
                        config?.Upn);
                }

                M365BrokerOptions flagOptions = Compose(null);
                TextWriter consoleOut = output ?? Console.Out;
                TextWriter consoleError = error ?? Console.Error;
                bool asJson = parsed.GetValue(json);
                if (flagOptions.Validate() is { } message)
                {
                    consoleError.WriteLine("ghcp: " + message);
                    return 2;
                }

                if (credentialFactory is not null)
                {
                    return await RunAsync(name, credentialFactory(flagOptions), asJson, consoleOut, consoleError, ct);
                }

                try
                {
                    return await RunComposedAsync(
                        config => Compose(config),
                        resolvedEnvironment, configureSocketsHandler, configureServices,
                        consoleOut, consoleError, name, asJson, ct);
                }
                catch (GhcpUsageException ex)
                {
                    consoleError.WriteLine("ghcp: " + ex.Message);
                    return 2;
                }
                catch (Exception ex) when (ex is GhcpConfigurationException or UpstreamTrustConfigurationException)
                {
                    consoleError.WriteLine("ghcp: " + ex.Message);
                    return 1;
                }
                catch (AppDataLocationException ex)
                {
                    consoleError.WriteLine("ghcp: " + ex.Message);
                    return 2;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    consoleError.WriteLine("ghcp: " + ex.Message);
                    return 1;
                }
            });

            command.Subcommands.Add(action);
        }
    }

    private static async Task<int> RunComposedAsync(
        Func<M365Config?, M365BrokerOptions> composeOptions,
        IPlatformEnvironment environment,
        Action<SocketsHttpHandler>? configureSocketsHandler,
        Action<IServiceCollection>? configureServices,
        TextWriter consoleOut,
        TextWriter consoleError,
        string action,
        bool json,
        CancellationToken ct)
    {
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);

        GhcpOptions resolved;
        string appDirectory;
        await using (ServiceProvider platform = services.BuildServiceProvider())
        {
            IAppDataLocation location = platform.GetRequiredService<IAppDataLocation>();
            appDirectory = location.GetAppDirectory();
            resolved = await GhcpOptionsResolver.ResolveAsync(
                new GhcpOptionInputs(),
                environment,
                platform.GetRequiredService<IOwnerOnlyFileStore>(),
                Path.Combine(appDirectory, "config.json"),
                warning => consoleError.WriteLine("ghcp: warning: " + warning),
                ct);
        }

        IWebProxy? proxy = resolved.UpstreamProxyMode.Value == UpstreamProxyMode.Environment
            ? EnvProxy.Create(environment)
            : null;
        M365BrokerOptions options = composeOptions(resolved.File.M365);
        if (options.Validate() is { } message)
        {
            consoleError.WriteLine("ghcp: " + message);
            return 2;
        }

        using UpstreamTrustAnchors? trustAnchors = await UpstreamTrustAnchors.LoadAsync(
            resolved.ExtraCaCertsPath.Value, resolved.ExtraCaCertsPathLabel, ct);
        CopilotHttpClientSetup.AddUpstreamClients(
            services, null, proxy, configureSocketsHandler, trustAnchors);
        configureServices?.Invoke(services);
        await using ServiceProvider provider = services.BuildServiceProvider();
        using Credential credential = Credential.Create(
            provider, options, notice => consoleError.WriteLine(notice), ct);
        return await RunAsync(action, credential, json, consoleOut, consoleError, ct);
    }

    private static async Task<int> RunAsync(string action, Credential credential, bool json,
        TextWriter output, TextWriter error, CancellationToken ct)
    {
        switch (action)
        {
            case "status":
                M365CommandOutput.Status(output, json, await credential.StatusAsync(ct));
                return 0;
            case "accounts":
                M365BrokerResult<IReadOnlyList<M365BrokerAccount>> accounts = await credential.AccountsAsync(ct);
                if (accounts.Failure is { } failure)
                {
                    return M365CommandOutput.Failure(output, error, json, failure);
                }

                M365CommandOutput.Accounts(output, json, accounts.Value!);
                return 0;
            case "install":
                M365BrokerResult<M365BackendInstallState> installed = await credential.InstallAsync(
                    notice => error.WriteLine(notice), ct);
                if (installed.Failure is { } installFailure)
                {
                    return M365CommandOutput.Failure(output, error, json, installFailure);
                }

                M365CommandOutput.Install(output, json, installed.Value!);
                return 0;
            default:
                M365BrokerResult<M365BrokerToken> result = action == "login"
                    ? await credential.SignInAsync(ct)
                    : await credential.TokenAsync(ct);
                if (result.Failure is { } tokenFailure)
                {
                    return M365CommandOutput.Failure(output, error, json, tokenFailure);
                }

                M365CommandOutput.Token(output, json, result.Value!);
                return 0;
        }
    }
}
