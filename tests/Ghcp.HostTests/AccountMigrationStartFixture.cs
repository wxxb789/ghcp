using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.StartCommand;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

internal static class AccountMigrationStartFixture
{
    public const string UsageBody =
        """{"copilot_plan":"individual","quota_reset_date":"2026-02-01","quota_snapshots":{}}""";

    public static TestHostEnvironment Environment(
        string home,
        bool interactive = false,
        Dictionary<string, string>? extra = null)
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GHCP_HOME"] = home,
            ["GHCP_EDITOR_VERSION_URL"] = "off",
        };
        if (extra is not null)
        {
            foreach ((string name, string value) in extra)
            {
                vars[name] = value;
            }
        }

        return new TestHostEnvironment(home, vars, isInteractiveTerminal: interactive);
    }

    public static StartCommandOptions LegacyOptions(
        string? token = null,
        string? apiBase = null,
        string? baseUrl = null,
        string? gheDomain = null,
        string? accountType = null) =>
        new(
            Host: "127.0.0.1",
            Port: null,
            GitHubToken: token,
            GitHubApiBaseUrl: apiBase,
            GitHubBaseUrl: baseUrl,
            AccountType: accountType)
        {
            GheDomain = gheDomain,
        };

    public sealed record StartRunResult(int ExitCode, string Output, string Error, string? BoundUrl);

    public static async Task<StartRunResult> StartAsync(
        StartCommandOptions options,
        TestHostEnvironment environment,
        Func<string, Task>? whileBound,
        CancellationToken ct,
        Func<HttpMessageHandler>? bootstrapHandler = null,
        IOwnerOnlyFileStore? storeOverride = null,
        IProcessLiveness? livenessOverride = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var bound = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        StartCommandOptions withBound = options with
        {
            BindEphemeralPort = url => bound.TrySetResult(url),
        };
        Task<int> run = StartCommand.RunAsync(
            withBound,
            environment,
            TimeProvider.System,
            output,
            error,
            cancellation.Token,
            bootstrapHandler,
            configurationLogger: null,
            approvalError: null,
            storeOverride,
            livenessOverride);

        Task first = await Task.WhenAny(bound.Task, run).WaitAsync(ct);
        if (ReferenceEquals(first, run))
        {
            int earlyExit = await run;
            return new StartRunResult(earlyExit, output.ToString(), error.ToString(), null);
        }

        string url = await bound.Task;
        Exception? callbackError = null;
        try
        {
            if (whileBound is not null)
            {
                await whileBound(url);
            }
        }
        catch (Exception ex)
        {
            callbackError = ex;
        }
        finally
        {
            cancellation.Cancel();
            await run.WaitAsync(ct);
        }

        int exitCode = await run;
        if (callbackError is not null)
        {
            throw callbackError;
        }

        return new StartRunResult(exitCode, output.ToString(), error.ToString(), url);
    }

    public static Action<SocketsHttpHandler> RecordAndBlockHosts(List<string> hosts) =>
        handler =>
        {
            handler.UseProxy = false;
            handler.ConnectCallback = (context, _) =>
            {
                lock (hosts)
                {
                    hosts.Add(context.DnsEndPoint.Host);
                }

                throw new InvalidOperationException("recorded connect to " + context.DnsEndPoint.Host);
            };
        };

    public static DelegateHttpHandler DeviceFlowHandler(
        List<Uri> requests,
        string accessToken = "ghu_FAKE_ghe_device_0001",
        string login = "mock-user")
    {
        return new DelegateHttpHandler((request, _) =>
        {
            Uri uri = request.RequestUri!;
            lock (requests)
            {
                requests.Add(uri);
            }

            string body = uri.AbsolutePath switch
            {
                "/login/device/code" =>
                    """{"device_code":"dev-ghe","user_code":"CODE","verification_uri":"https://company.ghe.com/login/device","expires_in":900,"interval":1}""",
                "/login/oauth/access_token" =>
                    $"{{\"access_token\":\"{accessToken}\",\"token_type\":\"bearer\",\"scope\":\"read:user\"}}",
                "/user" => $"{{\"login\":\"{login}\"}}",
                "/copilot_internal/user" => UsageBody,
                _ => "{}",
            };
            return Task.FromResult(new HttpResponseMessage(
                uri.AbsolutePath is "/login/device/code" or "/login/oauth/access_token" or "/user" or "/copilot_internal/user"
                    ? HttpStatusCode.OK
                    : HttpStatusCode.NotFound)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        });
    }

    public static async Task<GitHubCredentialSnapshot?> ReadCredentialsAsync(
        string home,
        CancellationToken ct = default)
    {
        await using ServiceProvider provider = BuildProvider(home);
        var store = new GitHubTokenStore(
            provider.GetRequiredService<IOwnerOnlyFileStore>(),
            provider.GetRequiredService<ICredentialProtector>());
        return await store.ReadAsync(
            GitHubTokenStore.CredentialsPath(home),
            onRepairWarning: null,
            ct);
    }

    public static string ReadConfig(string home) =>
        File.ReadAllText(Path.Combine(home, "config.json"), Encoding.UTF8);

    public static string JournalPath(string home) =>
        Path.Combine(home, "account-management-transaction.json");

    public static bool HasAccountRouting(string home)
    {
        string path = Path.Combine(home, "config.json");
        if (!File.Exists(path))
        {
            return false;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        return document.RootElement.TryGetProperty("accountRouting", out _);
    }

    public static string? StoredGheDomain(GitHubCredentialSnapshot? snapshot, string? accountName = null)
    {
        if (snapshot is null)
        {
            return null;
        }

        string name = accountName ?? snapshot.ActiveAccount;
        return snapshot.Accounts[name].GheDomain;
    }

    public static void DeleteDirectory(string home)
    {
        if (Directory.Exists(home))
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static ServiceProvider BuildProvider(string home)
    {
        TestHostEnvironment environment = Environment(home);
        var services = new ServiceCollection();
        PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);
        return services.BuildServiceProvider();
    }
}
