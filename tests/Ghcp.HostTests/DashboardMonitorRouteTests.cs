using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.DashboardBehavior;
using Ghcp.Features.RequestActivity;
using Ghcp.MockUpstream;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class DashboardMonitorRouteTests
{
    private const string ChatJson = """{"id":"completion","object":"chat.completion","model":"served","choices":[{"index":0,"message":{"role":"assistant","content":"SECRET_RESPONSE_BODY_0016a"},"finish_reason":"stop"}]}""";

    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    private static Task<HttpResponseMessage> SendAsync(
        TestApp app,
        string path,
        string? host = null,
        string? origin = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + path);
        if (host is not null)
        {
            request.Headers.TryAddWithoutValidation("Host", host);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        return app.Client.SendAsync(request, ct);
    }

    private static Task<HttpResponseMessage> SendRoutedAsync(
        RoutedHostApp app,
        string path,
        string host,
        string? origin = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + path);
        request.Headers.TryAddWithoutValidation("Host", host);
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        return app.Client.SendAsync(request, ct);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));

    private static async Task AssertBaseHeadersAsync(HttpResponseMessage response, string because)
    {
        await Assert.That(Header(response, "cache-control")).IsEqualTo("no-store").Because(because);
        await Assert.That(Header(response, "cross-origin-resource-policy")).IsEqualTo("same-origin").Because(because);
        await Assert.That(Header(response, "referrer-policy")).IsEqualTo("no-referrer").Because(because);
        await Assert.That(Header(response, "x-content-type-options")).IsEqualTo("nosniff").Because(because);
        await Assert.That(Header(response, "x-frame-options")).IsEqualTo("DENY").Because(because);
    }

    [Test]
    public async Task OverviewEnvelopeAndFieldsLegacy(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(T0));
        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        await AssertBaseHeadersAsync(response, "overview");
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(1);
        await Assert.That(root.GetProperty("generatedAt").GetString()).IsEqualTo("2026-12-27T00:00:00.000Z");
        await Assert.That(root.GetProperty("status").GetString()).IsIn("ok", "degraded");
        await Assert.That(root.GetProperty("version").GetString()).IsNotNull();
        await Assert.That(root.GetProperty("startedAt").GetString()).IsEqualTo("2026-12-27T00:00:00.000Z");
        await Assert.That(root.GetProperty("uptimeMs").GetInt64()).IsEqualTo(0);
        JsonElement auth = root.GetProperty("auth");
        await Assert.That(auth.GetProperty("upstream").GetString()).IsEqualTo("github");
        await Assert.That(auth.TryGetProperty("identity", out _)).IsFalse();
        await Assert.That(auth.GetProperty("github").GetProperty("status").GetString()).IsEqualTo("unknown");
        await Assert.That(auth.GetProperty("github").GetProperty("accountType").GetString()).IsEqualTo("individual");
        await Assert.That(auth.GetProperty("copilot").GetProperty("modelsLoaded").GetBoolean()).IsTrue();
        JsonElement accounts = auth.GetProperty("accounts");
        await Assert.That(accounts.GetProperty("currentAccount").GetString()).IsEqualTo("default");
        await Assert.That(accounts.GetProperty("defaultAccount").GetString()).IsEqualTo("default");
        await Assert.That(accounts.GetProperty("totalAccounts").GetInt32()).IsEqualTo(1);
        await Assert.That(root.GetProperty("quota").GetProperty("status").GetString()).IsIn("ok", "unavailable");
        JsonElement activity = root.GetProperty("activity");
        await Assert.That(activity.GetProperty("activeRequests").GetInt32()).IsEqualTo(0);
        await Assert.That(activity.GetProperty("recentRequests").GetInt32()).IsEqualTo(0);
        JsonElement queue = activity.GetProperty("upstreamQueue");
        await Assert.That(queue.GetProperty("concurrency").GetInt64()).IsEqualTo(10);
        await Assert.That(queue.GetProperty("active").GetInt32()).IsEqualTo(0);
        await Assert.That(queue.GetProperty("pending").GetInt32()).IsEqualTo(0);
        await Assert.That(queue.GetProperty("maxPending").GetInt32()).IsEqualTo(1000);
        await Assert.That(queue.GetProperty("accountCooldown").GetBoolean()).IsFalse();
        await Assert.That(queue.GetProperty("modelCooldowns").GetInt32()).IsEqualTo(0);
    }

    [Test]
    public async Task OverviewRoutedAccountsReflectRegistry(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            [RoutedHostApp.Account("a"), RoutedHostApp.Account("b")]);
        using (HttpResponseMessage response = await SendRoutedAsync(app, "/dashboard/api/overview", "base.localhost", ct: ct))
        {
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(response, ct);
            JsonElement accounts = document.RootElement.GetProperty("auth").GetProperty("accounts");
            await Assert.That(accounts.GetProperty("currentAccount").GetString()).IsEqualTo("a");
            await Assert.That(accounts.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
            await Assert.That(accounts.GetProperty("totalAccounts").GetInt32()).IsEqualTo(2);
        }

        using HttpResponseMessage second = await SendRoutedAsync(app, "/dashboard/api/overview", "b.localhost", ct: ct);
        await Assert.That((int)second.StatusCode).IsEqualTo(200);
        using JsonDocument secondDocument = await ReadJsonAsync(second, ct);
        JsonElement secondAccounts = secondDocument.RootElement.GetProperty("auth").GetProperty("accounts");
        await Assert.That(secondAccounts.GetProperty("currentAccount").GetString()).IsEqualTo("b");
        await Assert.That(secondAccounts.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
        await Assert.That(secondAccounts.GetProperty("totalAccounts").GetInt32()).IsEqualTo(2);
    }

    [Test]
    public async Task OverviewNoTokensOrUnsafeQuota(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(T0));
        await app.ControlAsync("{\"usageBody\":\"{\\\"error\\\":\\\"ghu_FAKE_0016a_alpha SECRET_PROMPT_0016a raw\\\"}\"}");
        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string body = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(body.Contains("ghu_FAKE_0016a_alpha", StringComparison.Ordinal)).IsFalse();
        await Assert.That(body.Contains("SECRET_PROMPT_0016a", StringComparison.Ordinal)).IsFalse();
        using JsonDocument document = JsonDocument.Parse(body);
        await Assert.That(document.RootElement.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("unavailable");
        await Assert.That(document.RootElement.GetProperty("quota").TryGetProperty("chat", out _)).IsFalse();
        await Assert.That(body.Contains("token", StringComparison.OrdinalIgnoreCase)).IsFalse();
    }

    [Test]
    public async Task OverviewQuotaStatusesOkUnavailableStale(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock);
        await app.ControlAsync("{\"usageStatus\":500}");
        using (HttpResponseMessage unavailable = await SendAsync(app, "/dashboard/api/overview", ct: ct))
        {
            using JsonDocument document = await ReadJsonAsync(unavailable, ct);
            await Assert.That(document.RootElement.GetProperty("quota").GetProperty("status").GetString()).IsEqualTo("unavailable");
        }

        await app.ControlAsync("{\"usageStatus\":null}");
        clock.Advance(TimeSpan.FromSeconds(61));
        string fetchedAt;
        using (HttpResponseMessage ok = await SendAsync(app, "/dashboard/api/overview", ct: ct))
        {
            using JsonDocument document = await ReadJsonAsync(ok, ct);
            JsonElement quota = document.RootElement.GetProperty("quota");
            await Assert.That(quota.GetProperty("status").GetString()).IsEqualTo("ok");
            await Assert.That(quota.GetProperty("plan").GetString()).IsEqualTo("individual");
            await Assert.That(quota.GetProperty("resetDate").GetString()).IsEqualTo("2026-02-01");
            await Assert.That(quota.GetProperty("premiumInteractions").GetProperty("entitlement").GetDouble()).IsEqualTo(300);
            await Assert.That(quota.GetProperty("chat").GetProperty("overagePermitted").GetBoolean()).IsFalse();
            await Assert.That(quota.GetProperty("completions").GetProperty("remaining").GetDouble()).IsEqualTo(250);
            fetchedAt = quota.GetProperty("fetchedAt").GetString()!;
        }

        await app.ControlAsync("{\"usageStatus\":500}");
        clock.Advance(TimeSpan.FromSeconds(61));
        using HttpResponseMessage stale = await SendAsync(app, "/dashboard/api/overview", ct: ct);
        using JsonDocument staleDocument = await ReadJsonAsync(stale, ct);
        JsonElement staleQuota = staleDocument.RootElement.GetProperty("quota");
        await Assert.That(staleQuota.GetProperty("status").GetString()).IsEqualTo("stale");
        await Assert.That(staleQuota.GetProperty("plan").GetString()).IsEqualTo("individual");
        await Assert.That(staleQuota.GetProperty("fetchedAt").GetString()).IsEqualTo(fetchedAt);
    }

    [Test]
    public async Task OverviewActivityAndQueueSnapshot(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(T0));
        using HttpResponseMessage chat = await HostFixture.PostChatAsync(
            app.Client,
            "/chat/completions",
            await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"), ct));
        await Assert.That((int)chat.StatusCode).IsEqualTo(200);
        _ = await chat.Content.ReadAsByteArrayAsync(ct);
        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        for (int index = 0; index < 10_000 && store.Snapshot().Recent.Count == 0; index++)
        {
            await Task.Yield();
        }

        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", ct: ct);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement activity = document.RootElement.GetProperty("activity");
        await Assert.That(activity.GetProperty("activeRequests").GetInt32()).IsEqualTo(0);
        await Assert.That(activity.GetProperty("recentRequests").GetInt32()).IsEqualTo(1);
        await Assert.That(activity.GetProperty("started").GetInt32()).IsEqualTo(1);
        await Assert.That(activity.GetProperty("completed").GetInt32()).IsEqualTo(1);
        await Assert.That(activity.GetProperty("failed").GetInt32()).IsEqualTo(0);
        await Assert.That(activity.GetProperty("aborted").GetInt32()).IsEqualTo(0);
        JsonElement queue = activity.GetProperty("upstreamQueue");
        await Assert.That(queue.GetProperty("concurrency").GetInt64()).IsEqualTo(10);
        await Assert.That(queue.GetProperty("active").GetInt32()).IsEqualTo(0);
        await Assert.That(queue.GetProperty("pending").GetInt32()).IsEqualTo(0);
        await Assert.That(queue.GetProperty("maxPending").GetInt32()).IsEqualTo(1000);
        await Assert.That(queue.GetProperty("accountCooldown").GetBoolean()).IsFalse();
        await Assert.That(queue.GetProperty("modelCooldowns").GetInt32()).IsEqualTo(0);
    }

    [Test]
    public async Task RequestsSnapshotCapacityOrderTotalsAndPath(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(T0));
        using (HttpResponseMessage health = await SendAsync(app, "/health", ct: ct))
        {
            await Assert.That((int)health.StatusCode).IsEqualTo(200);
            _ = await health.Content.ReadAsStringAsync(ct);
        }

        using (HttpResponseMessage chat = await HostFixture.PostChatAsync(
            app.Client,
            "/chat/completions",
            await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"), ct)))
        {
            await Assert.That((int)chat.StatusCode).IsEqualTo(200);
            _ = await chat.Content.ReadAsByteArrayAsync(ct);
        }

        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        for (int index = 0; index < 10_000 && store.Snapshot().Recent.Count < 2; index++)
        {
            await Task.Yield();
        }

        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/requests", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response, "requests");
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(1);
        await Assert.That(root.GetProperty("capacity").GetInt32()).IsEqualTo(256);
        await Assert.That(root.GetProperty("active").GetArrayLength()).IsEqualTo(0);
        JsonElement recent = root.GetProperty("recent");
        await Assert.That(recent.GetArrayLength()).IsEqualTo(2);
        await Assert.That(recent[0].GetProperty("endpoint").GetString()).IsEqualTo("/chat/completions");
        await Assert.That(recent[0].GetProperty("path").GetString()).IsEqualTo("passthrough-patched");
        await Assert.That(recent[0].GetProperty("state").GetString()).IsEqualTo("completed");
        await Assert.That(recent[1].GetProperty("endpoint").GetString()).IsEqualTo("/health");
        await Assert.That(recent[1].TryGetProperty("path", out _)).IsFalse();
        JsonElement totals = root.GetProperty("totals");
        await Assert.That(totals.GetProperty("started").GetInt32()).IsEqualTo(2);
        await Assert.That(totals.GetProperty("completed").GetInt32()).IsEqualTo(2);
        await Assert.That(totals.GetProperty("failed").GetInt32()).IsEqualTo(0);
        await Assert.That(totals.GetProperty("aborted").GetInt32()).IsEqualTo(0);
        JsonElement effectCounts = root.GetProperty("effectCounts");
        string[] keys = effectCounts.EnumerateObject().Select(static property => property.Name).ToArray();
        await Assert.That(keys.SequenceEqual(keys.OrderBy(static key => key, StringComparer.Ordinal))).IsTrue();
        await Assert.That(effectCounts.GetProperty("strategy.chat_completions").GetInt32()).IsEqualTo(1);
    }

    [Test]
    public async Task ModelsCatalogAndTargetsRouted(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            [RoutedHostApp.Account("a"), RoutedHostApp.Account("b")]);
        using HttpResponseMessage response = await SendRoutedAsync(app, "/dashboard/api/models", "base.localhost", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await AssertBaseHeadersAsync(response, "models");
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement root = document.RootElement;
        await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(1);
        JsonElement target = root.GetProperty("target");
        await Assert.That(target.GetProperty("name").GetString()).IsEqualTo("a");
        await Assert.That(target.GetProperty("hostname").GetString()).IsEqualTo("a.localhost");
        await Assert.That(target.GetProperty("upstream").GetString()).IsEqualTo("github");
        await Assert.That(target.GetProperty("current").GetBoolean()).IsTrue();
        JsonElement targets = root.GetProperty("targets");
        await Assert.That(targets.GetArrayLength()).IsEqualTo(2);
        await Assert.That(targets[0].GetProperty("name").GetString()).IsEqualTo("a");
        await Assert.That(targets[0].GetProperty("hostname").GetString()).IsEqualTo("a.localhost");
        await Assert.That(targets[0].GetProperty("upstream").GetString()).IsEqualTo("github");
        await Assert.That(targets[0].GetProperty("isDefault").GetBoolean()).IsTrue();
        await Assert.That(targets[1].GetProperty("name").GetString()).IsEqualTo("b");
        await Assert.That(targets[1].GetProperty("isDefault").GetBoolean()).IsFalse();
        JsonElement models = root.GetProperty("models");
        await Assert.That(models.GetArrayLength()).IsEqualTo(1);
        JsonElement model = models[0];
        await Assert.That(model.GetProperty("id").GetString()).IsEqualTo("model-a");
        await Assert.That(model.GetProperty("name").GetString()).IsEqualTo("model-a");
        await Assert.That(model.TryGetProperty("upstream", out _)).IsTrue();
        await Assert.That(model.TryGetProperty("effective", out _)).IsTrue();
    }

    [Test]
    public async Task ModelsTargetParameterSelectsOtherAndRejectsUnknown(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            [RoutedHostApp.Account("a"), RoutedHostApp.Account("b")]);
        using (HttpResponseMessage other = await SendRoutedAsync(app, "/dashboard/api/models?target=b", "base.localhost", ct: ct))
        {
            await Assert.That((int)other.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(other, ct);
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("target").GetProperty("name").GetString()).IsEqualTo("b");
            await Assert.That(root.GetProperty("target").GetProperty("hostname").GetString()).IsEqualTo("b.localhost");
            await Assert.That(root.GetProperty("target").GetProperty("current").GetBoolean()).IsFalse();
            await Assert.That(root.GetProperty("models")[0].GetProperty("id").GetString()).IsEqualTo("model-b");
        }

        using (HttpResponseMessage repeated = await SendRoutedAsync(
            app,
            "/dashboard/api/models?target=b&target=a",
            "base.localhost",
            ct: ct))
        {
            await Assert.That((int)repeated.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(repeated, ct);
            await Assert.That(document.RootElement.GetProperty("target").GetProperty("name").GetString()).IsEqualTo("b");
        }

        using (HttpResponseMessage emptyTarget = await SendRoutedAsync(app, "/dashboard/api/models?target=", "base.localhost", ct: ct))
        {
            await Assert.That((int)emptyTarget.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(emptyTarget, ct);
            await Assert.That(document.RootElement.GetProperty("target").GetProperty("name").GetString()).IsEqualTo("a");
        }

        using HttpResponseMessage missing = await SendRoutedAsync(app, "/dashboard/api/models?target=zzz", "base.localhost", ct: ct);
        await Assert.That((int)missing.StatusCode).IsEqualTo(404);
        await AssertBaseHeadersAsync(missing, "unknown target");
        await Assert.That(missing.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        string body = await missing.Content.ReadAsStringAsync(ct);
        await Assert.That(body).IsEqualTo("""{"error":{"message":"Unknown target \"zzz\".","type":"invalid_request_error"}}""");

        string escapedTarget = Uri.EscapeDataString("a\"b\\c\nd");
        using HttpResponseMessage quoted = await SendRoutedAsync(
            app,
            "/dashboard/api/models?target=" + escapedTarget,
            "base.localhost",
            ct: ct);
        await Assert.That((int)quoted.StatusCode).IsEqualTo(404);
        using JsonDocument quotedDocument = await ReadJsonAsync(quoted, ct);
        await Assert.That(quotedDocument.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Unknown target \"a\\\"b\\\\c\\nd\".");

        string controlTarget = "a\u001f\u007f\u2028\u2029😀\b\f\n\r\t";
        using HttpResponseMessage quotedControls = await SendRoutedAsync(
            app,
            "/dashboard/api/models?target=" + Uri.EscapeDataString(controlTarget),
            "base.localhost",
            ct: ct);
        await Assert.That((int)quotedControls.StatusCode).IsEqualTo(404);
        using JsonDocument controlsDocument = await ReadJsonAsync(quotedControls, ct);
        await Assert.That(controlsDocument.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Unknown target \"a\\u001f\u007f\u2028\u2029😀\\b\\f\\n\\r\\t\".");
    }

    [Test]
    public async Task ModelsTargetPickerDetachedLegacy(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(T0));
        using (HttpResponseMessage response = await SendAsync(app, "/dashboard/api/models", ct: ct))
        {
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(response, ct);
            JsonElement root = document.RootElement;
            JsonElement target = root.GetProperty("target");
            await Assert.That(target.GetProperty("name").GetString()).IsEqualTo("default");
            await Assert.That(target.GetProperty("upstream").GetString()).IsEqualTo("github");
            await Assert.That(target.GetProperty("current").GetBoolean()).IsTrue();
            await Assert.That(target.TryGetProperty("hostname", out _)).IsFalse();
            await Assert.That(root.GetProperty("targets").GetArrayLength()).IsEqualTo(0);
            await Assert.That(root.GetProperty("models").GetArrayLength()).IsEqualTo(8);
        }

        using (HttpResponseMessage requested = await SendAsync(app, "/dashboard/api/models?target=default", ct: ct))
        {
            await Assert.That((int)requested.StatusCode).IsEqualTo(200);
            await Assert.That(ct.IsCancellationRequested).IsFalse();
        }

        using HttpResponseMessage foreign = await SendAsync(app, "/dashboard/api/models?target=b", ct: ct);
        await Assert.That((int)foreign.StatusCode).IsEqualTo(404);
        await AssertBaseHeadersAsync(foreign, "legacy unknown target");
    }

    [Test]
    public async Task BehaviorLiveRoutingFollowsSelectedCatalog(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            [
                RoutedHostApp.Account("a"),
                RoutedHostApp.Account("b", modelsBody: RoutedHostApp.Catalog("claude-sonnet-5")),
            ]);
        using (HttpResponseMessage a = await SendRoutedAsync(app, "/dashboard/api/behavior", "base.localhost", ct: ct))
        {
            await Assert.That((int)a.StatusCode).IsEqualTo(200);
            using JsonDocument document = await ReadJsonAsync(a, ct);
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("schemaVersion").GetInt32()).IsEqualTo(1);
            JsonElement routing = root.GetProperty("modelRouting");
            await Assert.That(routing.GetProperty("autoCorrect").GetProperty("enabled").GetBoolean()).IsTrue();
            JsonElement fallbacks = routing.GetProperty("familyFallbacks");
            await Assert.That(fallbacks.GetProperty("claudeOpus").GetString()).IsEqualTo("claude-opus-5.5");
            await Assert.That(fallbacks.GetProperty("claudeSonnet").GetString()).IsEqualTo("claude-sonnet-5.5");
            await Assert.That(fallbacks.GetProperty("claudeHaiku").GetString()).IsEqualTo("claude-haiku-5.5");
            await Assert.That(routing.GetProperty("compact").GetProperty("enabled").GetBoolean()).IsFalse();
            await Assert.That(routing.GetProperty("compact").TryGetProperty("smallModel", out _)).IsFalse();
            await Assert.That(routing.GetProperty("rewrites").GetArrayLength()).IsEqualTo(0);
            await Assert.That(routing.GetProperty("overloadFallbacks").EnumerateObject().Count()).IsEqualTo(0);
            JsonElement strategies = root.GetProperty("strategies");
            await Assert.That(strategies.GetProperty("messages").EnumerateArray().Select(static value => value.GetString()!).SequenceEqual(
                ["native-messages", "responses-api", "chat-completions"])).IsTrue();
            await Assert.That(strategies.GetProperty("responses").EnumerateArray().Select(static value => value.GetString()!).SequenceEqual(
                ["responses-passthrough", "responses-chat-completions"])).IsTrue();
            await Assert.That(strategies.GetProperty("chatCompletions").EnumerateArray().Select(static value => value.GetString()!).SequenceEqual(
                ["chat-completions"])).IsTrue();
            JsonElement parameters = root.GetProperty("parameterHandling");
            await Assert.That(parameters.GetProperty("responsesFiltersReplaceDefault").GetBoolean()).IsFalse();
            await Assert.That(parameters.GetProperty("responsesFilters").GetArrayLength()).IsEqualTo(0);
            await Assert.That(parameters.GetProperty("responsesOutputTokenFloor").GetInt32()).IsEqualTo(16);
            await Assert.That(parameters.GetProperty("chatMaxCompletionTokenModels").GetArrayLength()).IsEqualTo(0);
            JsonElement context = root.GetProperty("contextManagement");
            await Assert.That(context.GetProperty("enabled").GetBoolean()).IsFalse();
            await Assert.That(context.GetProperty("defaultCompactThreshold").GetInt32()).IsEqualTo(50_000);
            JsonElement tools = root.GetProperty("toolCompatibility");
            await Assert.That(tools.GetProperty("responsesChatCompletionsFallback").GetBoolean()).IsFalse();
            await Assert.That(tools.GetProperty("functionApplyPatch").GetBoolean()).IsTrue();
            await Assert.That(tools.GetProperty("remoteResponsesImageUrlsRejected").GetBoolean()).IsTrue();
            await Assert.That(tools.GetProperty("unresolvableResponsesItemsFiltered").GetBoolean()).IsTrue();
        }

        using (HttpResponseMessage b = await SendRoutedAsync(app, "/dashboard/api/behavior", "b.localhost", ct: ct))
        {
            using JsonDocument document = await ReadJsonAsync(b, ct);
            JsonElement fallbacks = document.RootElement.GetProperty("modelRouting").GetProperty("familyFallbacks");
            await Assert.That(fallbacks.GetProperty("claudeSonnet").GetString()).IsEqualTo("claude-sonnet-5");
            await Assert.That(fallbacks.GetProperty("claudeOpus").GetString()).IsEqualTo("claude-opus-5.5");
            await Assert.That(fallbacks.GetProperty("claudeHaiku").GetString()).IsEqualTo("claude-haiku-5.5");
        }

        await using TestApp empty = await HostFixture.StartAsync(
            timeProvider: new FakeTimeProvider(T0),
            modelsBody: "{\"data\":[]}");
        using HttpResponseMessage emptyResponse = await SendAsync(empty, "/dashboard/api/behavior", ct: ct);
        using JsonDocument emptyDocument = await ReadJsonAsync(emptyResponse, ct);
        await Assert.That(emptyDocument.RootElement.GetProperty("modelRouting").GetProperty("autoCorrect").GetProperty("enabled").GetBoolean())
            .IsFalse();
    }

    [Test]
    public async Task BehaviorEffectsReflectLiveCounts(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: new FakeTimeProvider(T0));
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            new MockScriptStep(
                Headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["content-type"] = "application/json" },
                Body: ChatJson));
        using (HttpResponseMessage chat = await app.Client.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, "http://localhost/chat/completions")
            {
                Content = new StringContent(
                    """{"model":"claude-opus-5-5","messages":[{"role":"user","content":"SECRET_PROMPT_0016a"}]}""",
                    Encoding.UTF8,
                    "application/json"),
            },
            ct))
        {
            await Assert.That((int)chat.StatusCode).IsEqualTo(200);
            _ = await chat.Content.ReadAsByteArrayAsync(ct);
        }

        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        for (int index = 0; index < 10_000 && store.Snapshot().Recent.Count == 0; index++)
        {
            await Task.Yield();
        }

        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/behavior", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument document = await ReadJsonAsync(response, ct);
        JsonElement effects = document.RootElement.GetProperty("effects");
        await Assert.That(effects.GetArrayLength()).IsGreaterThanOrEqualTo(35);
        string[] ids = effects.EnumerateArray().Select(static effect => effect.GetProperty("id").GetString()!).ToArray();
        await Assert.That(ids[0]).IsEqualTo("model.auto_correct");
        await Assert.That(ids[4]).IsEqualTo("model.overload_fallback");
        await Assert.That(ids[34]).IsEqualTo("recovery.budget_exhausted");
        await Assert.That(effects[0].GetProperty("category").GetString()).IsEqualTo("Model routing");
        await Assert.That(effects[0].GetProperty("label").GetString()).IsEqualTo("Model ID auto-corrected");
        await Assert.That(effects[0].GetProperty("count").GetInt32()).IsEqualTo(1);
        int strategyIndex = Array.IndexOf(ids, "strategy.chat_completions");
        await Assert.That(effects[strategyIndex].GetProperty("count").GetInt32()).IsEqualTo(1);
        await Assert.That(ids.Skip(35).SequenceEqual(ids.Skip(35).OrderBy(static id => id, StringComparer.Ordinal))).IsTrue();
    }

    [Test]
    public async Task DashboardRequestsExcludedFromActivityAndLog(CancellationToken ct)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        await using TestApp app = await HostFixture.StartAsync(
            verbose: true,
            consoleOut: stdout,
            consoleError: stderr,
            timeProvider: new FakeTimeProvider(T0));
        foreach (string path in new[] { "/dashboard/api/overview", "/dashboard/api/requests", "/dashboard/api/models", "/dashboard/api/behavior" })
        {
            using HttpResponseMessage response = await SendAsync(app, path, ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(path);
        }

        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent).IsEmpty();
        await Assert.That(snapshot.Totals).IsEqualTo(new RequestActivityTotals(0, 0, 0, 0));
        await Assert.That(stdout.ToString()).IsEqualTo(string.Empty);
        await Assert.That(stderr.ToString()).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task GuardBaseHeadersOnRoutesAndErrors(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: new FakeTimeProvider(T0),
            configureBuilder: builder =>
            {
                builder.Services.RemoveAll<DashboardBehaviorInput>();
                builder.Services.AddSingleton(new DashboardBehaviorInput
                {
                    LiveModelRouting = static () => throw new InvalidOperationException("boom"),
                });
            });
        foreach (string path in new[] { "/dashboard/api/overview", "/dashboard/api/requests", "/dashboard/api/models" })
        {
            using HttpResponseMessage success = await SendAsync(app, path, ct: ct);
            await Assert.That((int)success.StatusCode).IsEqualTo(200).Because(path);
            await AssertBaseHeadersAsync(success, path);
        }

        using (HttpResponseMessage forbidden = await SendAsync(app, "/dashboard/api/overview", origin: "http://evil.example", ct: ct))
        {
            await Assert.That((int)forbidden.StatusCode).IsEqualTo(403);
            await AssertBaseHeadersAsync(forbidden, "403");
        }

        using (HttpResponseMessage notFound = await SendAsync(app, "/dashboard/api/models?target=missing", ct: ct))
        {
            await Assert.That((int)notFound.StatusCode).IsEqualTo(404);
            await AssertBaseHeadersAsync(notFound, "404");
        }

        using HttpResponseMessage failed = await SendAsync(app, "/dashboard/api/behavior", ct: ct);
        await Assert.That((int)failed.StatusCode).IsEqualTo(500);
        await AssertBaseHeadersAsync(failed, "500");
    }

    [Test]
    public async Task OverviewRedactionOfFixtureTokensAndPrompts(CancellationToken ct)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        await using TestApp app = await HostFixture.StartAsync(
            verbose: true,
            consoleOut: stdout,
            consoleError: stderr,
            timeProvider: new FakeTimeProvider(T0));
        app.Control.SetScript(
            MockEndpointMap.ChatPath,
            new MockScriptStep(
                Headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["content-type"] = "application/json" },
                Body: ChatJson));
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/chat/completions")
        {
            Content = new StringContent(
                """{"model":"claude-opus-5-5","messages":[{"role":"user","content":"SECRET_PROMPT_0016a do-not-log-this-prompt"}]}""",
                Encoding.UTF8,
                "application/json"),
        };
        using (HttpResponseMessage chat = await app.Client.SendAsync(request, ct))
        {
            await Assert.That((int)chat.StatusCode).IsEqualTo(200);
            _ = await chat.Content.ReadAsByteArrayAsync(ct);
        }

        string[] forbidden = await ReadForbiddenStringsAsync(ct);
        foreach (string path in new[] { "/dashboard/api/overview", "/dashboard/api/requests", "/dashboard/api/behavior", "/dashboard/api/models" })
        {
            using HttpResponseMessage response = await SendAsync(app, path, ct: ct);
            string body = await response.Content.ReadAsStringAsync(ct);
            foreach (string value in forbidden)
            {
                await Assert.That(body.Contains(value, StringComparison.Ordinal)).IsFalse().Because($"{path} leaked {value}");
            }
        }

        string output = stdout.ToString() + stderr.ToString();
        foreach (string value in forbidden)
        {
            await Assert.That(output.Contains(value, StringComparison.Ordinal)).IsFalse().Because($"console leaked {value}");
        }
    }

    private static async Task<string[]> ReadForbiddenStringsAsync(CancellationToken ct)
    {
        string path = Path.Combine(
            HostFixture.RepoRoot(),
            "tests",
            "Ghcp.CodecTests",
            "Fixtures",
            "RequestActivity",
            "redaction-corpus.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        var values = new List<string>();
        foreach (string group in new[] { "tokens", "prompts" })
        {
            values.AddRange(document.RootElement.GetProperty(group).EnumerateArray().Select(static item => item.GetString()!));
        }

        return [.. values];
    }
}
