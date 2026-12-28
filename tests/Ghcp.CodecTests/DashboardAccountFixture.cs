using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Ghcp.Platform.Unix;

namespace Ghcp.CodecTests;

internal sealed class DashboardAccountFixture : IDisposable
{
    private readonly string _directory;

    public DashboardAccountFixture(
        CompiledAccountRouting routing,
        bool routingEnabled,
        IReadOnlyList<AccountRuntime> runtimes,
        string credentialsJson,
        string configJson,
        IReadOnlyDictionary<string, Action>? refreshCleanups = null)
    {
        _directory = Directory.CreateTempSubdirectory("ghcp-dashboard-account-").FullName;
        Paths = AccountManagementPaths.FromAppDirectory(_directory);
        Store = new AccountRegistryTestStore();
        File.WriteAllText(Paths.CredentialsPath, credentialsJson);
        File.WriteAllText(Paths.ConfigPath, configJson);
        GhcpConfigFile snapshot;
        try
        {
            snapshot = new ConfigFileReader(Store)
                .ReadAsync(Paths.ConfigPath, _ => { }, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }
        catch (GhcpConfigurationException)
        {
            snapshot = GhcpConfigFile.Empty;
        }

        ConfigStore = new ConfigFileStore(Paths.ConfigPath, Store, _ => { }, initialSnapshot: snapshot);
        TokenStore = new GitHubTokenStore(Store, new UnixCredentialProtector());
        Table = new AccountRuntimeTable();
        if (routingEnabled)
        {
            Table.Configure(routing, runtimes);
        }
        else
        {
            Table.ConfigureLegacy(runtimes[0]);
        }

        Registry = new AccountRegistry(
            routing,
            routingEnabled,
            runtimes,
            Paths,
            Store,
            new ExitedLiveness(),
            ConfigStore,
            TokenStore,
            applyRuntime: Publish,
            refreshCleanups: refreshCleanups);
    }

    public AccountManagementPaths Paths { get; }

    public AccountRegistryTestStore Store { get; }

    public ConfigFileStore ConfigStore { get; }

    public GitHubTokenStore TokenStore { get; }

    public AccountRuntimeTable Table { get; }

    public AccountRegistry Registry { get; }

    public List<PublishRecord> Publishes { get; } = [];

    public List<string> Events { get; } = [];

    public static AccountRuntime Runtime(string name) => new()
    {
        Name = name,
        TargetKind = AccountTargetKind.Github,
        GitHubToken = "ghu_test",
        GitHubApiBaseUrl = new Uri("https://api.test/"),
        Bearer = null!,
        Catalog = null!,
        Queue = null!,
        Dispatcher = null!,
        Guard = null,
    };

    public static CompiledAccountRouting Routing(
        string defaultAccount,
        params (string Account, string Hostname)[] hostnames)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string account, string hostname) in hostnames)
        {
            map[hostname] = account;
        }

        return AccountRoutingCompiler.Compile(
            new AccountRoutingConfig("localhost", defaultAccount, map),
            hostnames.Select(static pair => pair.Account));
    }

    public static string Credentials(params (string Name, string Token, string? GheDomain)[] accounts) =>
        Credentials("default", accounts);

    public static string Credentials(
        string activeAccount,
        params (string Name, string Token, string? GheDomain)[] accounts)
    {
        var root = new System.Text.Json.Nodes.JsonObject
        {
            ["version"] = 1,
            ["activeAccount"] = activeAccount,
        };
        var accountsNode = new System.Text.Json.Nodes.JsonObject();
        foreach ((string name, string token, string? gheDomain) in accounts)
        {
            var entry = new System.Text.Json.Nodes.JsonObject
            {
                ["githubToken"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(token)),
            };
            if (gheDomain is not null)
            {
                entry["gheDomain"] = gheDomain;
            }

            accountsNode[name] = entry;
        }

        root["accounts"] = accountsNode;
        return root.ToJsonString();
    }

    public static async Task<AccountManagementException?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (AccountManagementException ex)
        {
            return ex;
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private void Publish(CompiledAccountRouting routing, IReadOnlyCollection<AccountRuntime> runtimes)
    {
        bool journalPresent = File.Exists(Paths.JournalPath);
        Publishes.Add(new PublishRecord(routing, [.. runtimes], journalPresent));
        Events.Add("publish");
        Table.Configure(routing, runtimes);
    }

    internal sealed record PublishRecord(
        CompiledAccountRouting Routing,
        IReadOnlyList<AccountRuntime> Runtimes,
        bool JournalPresent);

    private sealed class ExitedLiveness : IProcessLiveness
    {
        public ProcessLivenessResult Probe(int pid) => ProcessLivenessResult.Exited;
    }
}
