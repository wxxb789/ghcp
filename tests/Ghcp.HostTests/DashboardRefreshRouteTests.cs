using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UsageStatus;
using Ghcp.Kernel.DashboardWire;
using Ghcp.MockUpstream;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class DashboardRefreshRouteTests
{
    private const string Host = "base.localhost";

    private const string UnavailableBody =
        """{"error":{"message":"Account management is unavailable for this process configuration.","type":"invalid_request_error"}}""";

    private const string ForbiddenBody =
        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}""";

    private static IReadOnlyList<MockAccount> Accounts() =>
    [
        RoutedHostApp.Account("a"),
        RoutedHostApp.Account("b"),
    ];

    private static CopilotUsage Usage() => new(
        "individual",
        "2026-02-01",
        new CopilotQuota(300, 297, 99, true, false),
        new CopilotQuota(0, 0, 100, false, false),
        new CopilotQuota(1000, 250, 25, false, true));

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? contentType = null,
        string? host = Host,
        string? origin = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path);
        if (host is not null)
        {
            request.Headers.TryAddWithoutValidation("Host", host);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (contentType is not null)
        {
            var content = new ByteArrayContent([]);
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            request.Content = content;
        }

        return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out IEnumerable<string>? values)
            ? string.Join(",", values)
            : response.Content.Headers.TryGetValues(name, out IEnumerable<string>? contentValues)
                ? string.Join(",", contentValues)
                : string.Empty;

    private static async Task AssertBaseHeadersAsync(HttpResponseMessage response, string because)
    {
        await Assert.That(Header(response, "cache-control")).IsEqualTo("no-store").Because(because);
        await Assert.That(Header(response, "cross-origin-resource-policy")).IsEqualTo("same-origin").Because(because);
        await Assert.That(Header(response, "referrer-policy")).IsEqualTo("no-referrer").Because(because);
        await Assert.That(Header(response, "x-content-type-options")).IsEqualTo("nosniff").Because(because);
        await Assert.That(Header(response, "x-frame-options")).IsEqualTo("DENY").Because(because);
    }

    private static bool IsMetadataStatus(string? status) =>
        status is "ok" or "stale" or "unavailable" or "not_applicable";

    [Test]
    public async Task RefreshReturnsPerAccountStatusesEnvelopeOverTwoAccountMock(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using HttpResponseMessage response = await SendAsync(app.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response, "refresh");
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        string requestId = Header(response, "x-request-id");
        await Assert.That(Guid.TryParse(requestId, out _)).IsTrue().Because(requestId);
        string body = await response.Content.ReadAsStringAsync(ct);
        foreach (string forbidden in new[] { "ghu_FAKE_a", "ghu_FAKE_b", "mock-copilot-a", "mock-copilot-b" })
        {
            await Assert.That(body.Contains(forbidden, StringComparison.Ordinal)).IsFalse().Because(forbidden);
        }

        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(1);
        await Assert.That(root.GetProperty("generatedAt").GetString()).IsNotNull();
        string status = root.GetProperty("status").GetString()!;
        await Assert.That(status).IsIn("ok", "partial", "unavailable");
        JsonElement accounts = root.GetProperty("accounts");
        await Assert.That(accounts.GetArrayLength()).IsEqualTo(2);
        string[] names = [.. accounts.EnumerateArray().Select(static row => row.GetProperty("name").GetString()!)];
        await Assert.That(names.SequenceEqual(["a", "b"])).IsTrue().Because(string.Join(",", names));
        var statuses = new List<string>();
        foreach (JsonElement row in accounts.EnumerateArray())
        {
            string github = row.GetProperty("github").GetProperty("status").GetString()!;
            string models = row.GetProperty("models").GetProperty("status").GetString()!;
            string quota = row.GetProperty("quota").GetProperty("status").GetString()!;
            await Assert.That(IsMetadataStatus(github)).IsTrue().Because(github);
            await Assert.That(IsMetadataStatus(models)).IsTrue().Because(models);
            await Assert.That(IsMetadataStatus(quota)).IsTrue().Because(quota);
            statuses.Add(github);
            statuses.Add(models);
            statuses.Add(quota);
        }

        List<string> effective = statuses.Where(static item => item != "not_applicable").ToList();
        string expectedStatus = effective.All(static item => item == "ok")
            ? "ok"
            : effective.Any(static item => item is "ok" or "stale") ? "partial" : "unavailable";
        await Assert.That(status).IsEqualTo(expectedStatus);
        await Assert.That(app.Registry.GetSnapshot().Accounts.All(static entry => entry.Runtime.GitHubLogin is not null)).IsTrue();
    }

    [Test]
    public async Task RefreshReturns409WhenRegistryDetachedOrRoutingDisabled(CancellationToken ct)
    {
        await using (TestApp detached = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(
                         new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero))))
        {
            using HttpResponseMessage response = await SendAsync(detached.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(409);
            await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(UnavailableBody);
            await AssertBaseHeadersAsync(response, "detached refresh");
        }

        await using (RoutedHostApp disabled = await RoutedHostApp.StartAsync(Accounts(), registryRoutingEnabled: false))
        {
            using HttpResponseMessage response = await SendAsync(disabled.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(409);
            await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(UnavailableBody);
            await AssertBaseHeadersAsync(response, "routing disabled refresh");
        }
    }

    [Test]
    public async Task ConcurrentHttpRefreshCoalescesAndHungSourceTimesOutToStalePartial(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int identityCalls = 0;
        int modelCalls = 0;
        int hangModels = 0;
        int hungModels = 0;
        int handlerEntries = 0;
        var hangStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var identity = new RouteIdentityRefresher(async token =>
        {
            int call = Interlocked.Increment(ref identityCalls);
            if (call == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            }
        });
        var models = new RouteModelRefresher(async token =>
        {
            if (Interlocked.Increment(ref modelCalls) > 2 && Volatile.Read(ref hangModels) == 1)
            {
                if (Interlocked.Increment(ref hungModels) == 2)
                {
                    hangStarted.TrySetResult();
                }

                await WaitForCancellationAsync(token);
            }
        });
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            timeProvider: clock,
            identityRefresher: identity,
            modelRefresher: models,
            configureBuilder: builder =>
            {
                // The quota source is scripted like the identity and model sources, so the coalescing,
                // timeout and status mapping under test never depend on the mock's HTTP timing.
                builder.Services.RemoveAll<DashboardQuotaCache>();
                builder.Services.AddSingleton(_ => new DashboardQuotaCache(
                    (_, _) => Task.FromResult(Usage()),
                    clock));
                builder.Services.RemoveAll<DashboardRefreshHandler>();
                builder.Services.AddSingleton<DashboardRefreshHandler>(sp => new BarrierRefreshHandler(
                    sp.GetRequiredService<AccountRegistryAccessor>(),
                    sp.GetRequiredService<DashboardMetadataRefresher>(),
                    sp.GetRequiredService<DashboardQuotaCache>(),
                    sp.GetRequiredService<TimeProvider>(),
                    () =>
                    {
                        if (Interlocked.Increment(ref handlerEntries) == 2)
                        {
                            secondEntered.TrySetResult();
                        }
                    }));
            });

        Task<HttpResponseMessage> firstRequest = SendAsync(app.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct);
        await started.Task.WaitAsync(ct);
        Task<HttpResponseMessage> secondRequest = SendAsync(app.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct);
        await secondEntered.Task.WaitAsync(ct);
        release.TrySetResult();
        using (HttpResponseMessage first = await firstRequest.WaitAsync(ct))
        using (HttpResponseMessage second = await secondRequest.WaitAsync(ct))
        {
            await Assert.That((int)first.StatusCode).IsEqualTo(200);
            await Assert.That((int)second.StatusCode).IsEqualTo(200);
            string firstBody = await first.Content.ReadAsStringAsync(ct);
            string secondBody = await second.Content.ReadAsStringAsync(ct);
            await Assert.That(secondBody).IsEqualTo(firstBody);
        }

        await Assert.That(identityCalls).IsEqualTo(2);
        await Assert.That(modelCalls).IsEqualTo(2);

        Volatile.Write(ref hangModels, 1);
        Task<HttpResponseMessage> hungRequest = SendAsync(app.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct);
        await hangStarted.Task.WaitAsync(ct);
        DashboardQuotaCache quotaCache = app.Services.GetRequiredService<DashboardQuotaCache>();
        await Task.WhenAll(app.Registry.GetSnapshot().Accounts.Select(
            account => quotaCache.RefreshAsync(account.Runtime, ct)));
        clock.Advance(TimeSpan.FromSeconds(5));
        using (HttpResponseMessage timedOut = await hungRequest.WaitAsync(ct))
        {
            await Assert.That((int)timedOut.StatusCode).IsEqualTo(200);
            await AssertBaseHeadersAsync(timedOut, "timed out refresh");
            using JsonDocument document = JsonDocument.Parse(await timedOut.Content.ReadAsStringAsync(ct));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("partial");
            foreach (JsonElement row in root.GetProperty("accounts").EnumerateArray())
            {
                await Assert.That(row.GetProperty("models").GetProperty("status").GetString()).IsEqualTo("stale");
                await Assert.That(row.GetProperty("github").GetProperty("status").GetString()).IsEqualTo("ok");
                await Assert.That(row.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("ok");
            }
        }

        Volatile.Write(ref hangModels, 0);
        using (HttpResponseMessage recovered = await SendAsync(app.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct))
        {
            await Assert.That((int)recovered.StatusCode).IsEqualTo(200);
            using JsonDocument document = JsonDocument.Parse(await recovered.Content.ReadAsStringAsync(ct));
            await Assert.That(document.RootElement.GetProperty("status").GetString()).IsEqualTo("ok");
        }
    }

    [Test]
    public async Task RefreshExcludedFromActivityAndLogBaseHeadersRedactionBodylessContentTypeRules(CancellationToken ct)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var identity = new RouteIdentityRefresher(
            _ => Task.FromException(new InvalidOperationException("ghu_FAKE_SECRET SECRET_PROMPT_0016c")));
        var models = new RouteModelRefresher(
            _ => Task.FromException(new InvalidOperationException("raw models failure ghu_FAKE_SECRET")));
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            timeProvider: new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero)),
            identityRefresher: identity,
            modelRefresher: models,
            consoleOut: stdout,
            consoleError: stderr,
            verbose: true);

        using (HttpResponseMessage response = await SendAsync(app.Client, HttpMethod.Post, "/dashboard/api/refresh", ct: ct))
        {
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await AssertBaseHeadersAsync(response, "bodyless refresh");
            string body = await response.Content.ReadAsStringAsync(ct);
            await Assert.That(body.Contains("ghu_FAKE_SECRET", StringComparison.Ordinal)).IsFalse();
            await Assert.That(body.Contains("SECRET_PROMPT_0016c", StringComparison.Ordinal)).IsFalse();
            await Assert.That(body.Contains("raw models failure", StringComparison.Ordinal)).IsFalse();
            await Assert.That(Guid.TryParse(Header(response, "x-request-id"), out _)).IsTrue();
        }

        using (HttpResponseMessage json = await SendAsync(
                   app.Client,
                   HttpMethod.Post,
                   "/dashboard/api/refresh",
                   contentType: "application/json; charset=utf-8",
                   ct: ct))
        {
            await Assert.That((int)json.StatusCode).IsEqualTo(200);
            await AssertBaseHeadersAsync(json, "json refresh");
        }

        using (HttpResponseMessage nonJson = await SendAsync(
                   app.Client,
                   HttpMethod.Post,
                   "/dashboard/api/refresh",
                   contentType: "text/plain",
                   ct: ct))
        {
            await Assert.That((int)nonJson.StatusCode).IsEqualTo(403);
            await Assert.That(await nonJson.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody);
            await AssertBaseHeadersAsync(nonJson, "non-json refresh");
        }

        using (HttpResponseMessage foreign = await SendAsync(
                   app.Client,
                   HttpMethod.Post,
                   "/dashboard/api/refresh",
                   origin: "http://evil.example",
                   ct: ct))
        {
            await Assert.That((int)foreign.StatusCode).IsEqualTo(403);
            await Assert.That(await foreign.Content.ReadAsStringAsync(ct)).IsEqualTo(ForbiddenBody);
            await AssertBaseHeadersAsync(foreign, "foreign origin refresh");
        }

        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent).IsEmpty();
        await Assert.That(snapshot.Totals.Started).IsEqualTo(0);
        string output = stdout.ToString() + stderr.ToString();
        await Assert.That(output.Contains("/dashboard/api/refresh", StringComparison.Ordinal)).IsFalse().Because(output);
        await Assert.That(output.Contains("ghu_FAKE_SECRET", StringComparison.Ordinal)).IsFalse().Because(output);
        await Assert.That(output.Contains("SECRET_PROMPT_0016c", StringComparison.Ordinal)).IsFalse().Because(output);
    }

    private sealed class RouteIdentityRefresher(Func<CancellationToken, Task> refresh) : IAccountIdentityRefresher
    {
        public Task RefreshAsync(CancellationToken cancellationToken) => refresh(cancellationToken);
    }

    private sealed class RouteModelRefresher(Func<CancellationToken, Task> refresh) : IAccountModelRefresher
    {
        public Task RefreshAsync(CancellationToken cancellationToken) => refresh(cancellationToken);
    }

    private sealed class BarrierRefreshHandler : DashboardRefreshHandler
    {
        private readonly Action _entered;

        public BarrierRefreshHandler(
            AccountRegistryAccessor accounts,
            DashboardMetadataRefresher refresher,
            DashboardQuotaCache quotaCache,
            TimeProvider timeProvider,
            Action entered)
            : base(accounts, refresher, quotaCache, timeProvider)
        {
            _entered = entered;
        }

        public override Task<MetadataRefreshResponse> RefreshAsync(DashboardRefreshRequest request)
        {
            Task<MetadataRefreshResponse> result = base.RefreshAsync(request);
            _entered();
            return result;
        }
    }

    private static async Task WaitForCancellationAsync(CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = token.Register(() => completion.TrySetCanceled(token));
        await completion.Task;
    }
}
