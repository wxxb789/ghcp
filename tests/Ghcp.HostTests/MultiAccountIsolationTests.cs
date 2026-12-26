using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class MultiAccountIsolationTests
{
    private const string ChatPath = "/chat/completions";
    private const string ResponsesPath = "/responses";

    private static IReadOnlyList<MockAccount> Accounts() =>
    [
        RoutedHostApp.Account("a"),
        RoutedHostApp.Account("b"),
    ];

    private static byte[] ChatBody(string model, bool stream = false)
    {
        string suffix = stream ? ",\"stream\":true" : "";
        return Encoding.UTF8.GetBytes(
            $$"""{"model":"{{model}}","messages":[{"role":"user","content":"hello"}]{{suffix}}}""");
    }

    private static async Task<HttpResponseMessage> PostJsonAsync(
        RoutedHostApp app,
        string path,
        string host,
        byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost" + path) { Content = content };
        request.Headers.Host = host;
        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
    }

    private static async Task<HttpResponseMessage> GetAsync(RoutedHostApp app, string path, string host)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + path);
        request.Headers.Host = host;
        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
    }

    private static string ReadCaptureLines(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return string.Empty;
        }

        return string.Join("\n", Directory.GetFiles(directory, "requests-*.jsonl").Select(File.ReadAllText));
    }

    private static List<IsolationCaptureEntry> Captures(string directory)
    {
        var entries = new List<IsolationCaptureEntry>();
        foreach (string line in ReadCaptureLines(directory).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            entries.Add(new IsolationCaptureEntry(
                root.GetProperty("path").GetString()!,
                root.TryGetProperty("account", out JsonElement account) ? account.GetString() : null,
                root.GetProperty("credentialsValid").GetBoolean()));
        }

        return entries;
    }

    [Test]
    public async Task EachAccountExchangesAndSendsItsOwnTokens(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using (HttpResponseMessage first = await PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a")))
        {
            await Assert.That((int)first.StatusCode).IsEqualTo(200);
        }

        using (HttpResponseMessage second = await PostJsonAsync(app, ChatPath, "b.localhost", ChatBody("model-b")))
        {
            await Assert.That((int)second.StatusCode).IsEqualTo(200);
        }

        List<IsolationCaptureEntry> captures = Captures(app.CaptureDirectory);
        IsolationCaptureEntry[] tokenLines = [.. captures.Where(entry => entry.Path == MockEndpointMap.TokenPath)];
        await Assert.That(tokenLines.Length).IsEqualTo(2);
        await Assert.That(string.Join(",", tokenLines.Select(entry => entry.Account).OrderBy(static name => name)))
            .IsEqualTo("a,b");
        IsolationCaptureEntry[] chatLines = [.. captures.Where(entry => entry.Path == ChatPath)];
        await Assert.That(chatLines.Length).IsEqualTo(2);
        await Assert.That(string.Join(",", chatLines.Select(entry => entry.Account).OrderBy(static name => name)))
            .IsEqualTo("a,b");
        await Assert.That(chatLines.All(entry => entry.CredentialsValid)).IsTrue();
        await Assert.That(app.Table.Runtimes["a"].Bearer.CurrentToken).IsNotEqualTo(app.Table.Runtimes["b"].Bearer.CurrentToken);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task EachAccountLoadsAndServesItsOwnCatalog(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using HttpResponseMessage a = await GetAsync(app, "/models", "a.localhost");
        using HttpResponseMessage b = await GetAsync(app, "/models", "b.localhost");
        string aBody = await a.Content.ReadAsStringAsync(ct);
        string bBody = await b.Content.ReadAsStringAsync(ct);

        await Assert.That((int)a.StatusCode).IsEqualTo(200);
        await Assert.That((int)b.StatusCode).IsEqualTo(200);
        await Assert.That(aBody.Contains("\"model-a\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(aBody.Contains("\"model-b\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(bBody.Contains("\"model-b\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(bBody.Contains("\"model-a\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task ModelResolutionFollowsTheSelectedCatalog(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        byte[] unknownForA = Encoding.UTF8.GetBytes("""{"model":"model-b","input":"hi"}""");
        byte[] knownForA = Encoding.UTF8.GetBytes("""{"model":"model-a","input":"hi"}""");
        byte[] knownForB = Encoding.UTF8.GetBytes("""{"model":"model-b","input":"hi"}""");

        using HttpResponseMessage rejected = await PostJsonAsync(app, ResponsesPath, "a.localhost", unknownForA);
        string rejectedBody = await rejected.Content.ReadAsStringAsync(ct);
        using HttpResponseMessage acceptedA = await PostJsonAsync(app, ResponsesPath, "a.localhost", knownForA);
        using HttpResponseMessage acceptedB = await PostJsonAsync(app, ResponsesPath, "b.localhost", knownForB);

        await Assert.That((int)rejected.StatusCode).IsEqualTo(400);
        await Assert.That(rejectedBody).Contains("The selected model could not be resolved.");
        await Assert.That((int)acceptedA.StatusCode).IsEqualTo(200);
        await Assert.That((int)acceptedB.StatusCode).IsEqualTo(200);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task AccountCooldownDoesNotBlockTheOtherAccount(CancellationToken ct)
    {
        var scriptA = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
        {
            [ChatPath] =
            [
                new MockScriptStep(
                    Status: 429,
                    Headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["retry-after"] = "300" }),
            ],
        };
        IReadOnlyList<MockAccount> accounts =
        [
            RoutedHostApp.Account("a", script: scriptA),
            RoutedHostApp.Account("b"),
        ];
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(accounts);

        using HttpResponseMessage cooled = await PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a"));
        await Assert.That((int)cooled.StatusCode).IsEqualTo(429);
        await Assert.That(app.Table.Runtimes["a"].Queue.Snapshot().AccountCooldown).IsTrue();
        await Assert.That(app.Table.Runtimes["b"].Queue.Snapshot().AccountCooldown).IsFalse();

        using HttpResponseMessage other = await PostJsonAsync(app, ChatPath, "b.localhost", ChatBody("model-b"));
        await Assert.That((int)other.StatusCode).IsEqualTo(200);
        using HttpResponseMessage stillCooled = await PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a"));
        await Assert.That((int)stillCooled.StatusCode).IsEqualTo(429);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task QueueSlotsArePartitionedPerAccount(CancellationToken ct)
    {
        var scriptA = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
        {
            [ChatPath] = [new MockScriptStep(Gate: "hold-a")],
        };
        IReadOnlyList<MockAccount> accounts =
        [
            RoutedHostApp.Account("a", script: scriptA),
            RoutedHostApp.Account("b"),
        ];
        var observer = new IsolationRecordingObserver();
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            accounts,
            upstreamQueueConcurrency: 1,
            configureBuilder: builder => builder.Services.AddSingleton<IUpstreamAdmissionObserver>(observer));

        Task<HttpResponseMessage> held = PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a", stream: true));
        await app.Mock.Control.ScriptGate("hold-a").Entered.WaitAsync(ct);
        using (HttpResponseMessage other = await PostJsonAsync(app, ChatPath, "b.localhost", ChatBody("model-b")))
        {
            await Assert.That((int)other.StatusCode).IsEqualTo(200);
        }

        Task<HttpResponseMessage> queued = PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a"));
        await observer.QueuedA.Task.WaitAsync(ct);
        await Assert.That(app.Table.Runtimes["a"].Queue.Snapshot().Active).IsEqualTo(1);
        await Assert.That(app.Table.Runtimes["a"].Queue.Snapshot().Pending).IsEqualTo(1);
        await Assert.That(app.Table.Runtimes["b"].Queue.Snapshot().Active).IsEqualTo(0);
        await Assert.That(app.Table.Runtimes["b"].Queue.Snapshot().Pending).IsEqualTo(0);

        app.Mock.Control.ScriptGate("hold-a").Release();
        using (HttpResponseMessage first = await held.WaitAsync(ct))
        {
            await Assert.That((int)first.StatusCode).IsEqualTo(200);
        }

        using (HttpResponseMessage second = await queued.WaitAsync(ct))
        {
            await Assert.That((int)second.StatusCode).IsEqualTo(200);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task RateLimitIsPartitionedPerAccount(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts(), rateLimitSeconds: 30);
        using HttpResponseMessage firstA = await GetAsync(app, "/models", "a.localhost");
        using HttpResponseMessage secondA = await GetAsync(app, "/models", "a.localhost");
        using HttpResponseMessage firstB = await GetAsync(app, "/models", "b.localhost");

        await Assert.That((int)firstA.StatusCode).IsEqualTo(200);
        await Assert.That((int)secondA.StatusCode).IsEqualTo(429);
        await Assert.That((int)firstB.StatusCode).IsEqualTo(200);
        await Assert.That(ReferenceEquals(app.Table.Runtimes["a"].Limiter, app.Table.Runtimes["b"].Limiter)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UnauthorizedRefreshOnlyRefreshesTheSelectedAccount(CancellationToken ct)
    {
        var scriptA = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
        {
            [ChatPath] = [new MockScriptStep(Status: 401)],
        };
        IReadOnlyList<MockAccount> accounts =
        [
            RoutedHostApp.Account("a", script: scriptA),
            RoutedHostApp.Account("b"),
        ];
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(accounts);

        using HttpResponseMessage refreshA = await PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a"));
        using HttpResponseMessage normalB = await PostJsonAsync(app, ChatPath, "b.localhost", ChatBody("model-b"));

        await Assert.That((int)refreshA.StatusCode).IsEqualTo(200);
        await Assert.That((int)normalB.StatusCode).IsEqualTo(200);
        await Assert.That(app.Mock.Control.GetAccountPathCount("a", MockEndpointMap.TokenPath)).IsEqualTo(2);
        await Assert.That(app.Mock.Control.GetAccountPathCount("b", MockEndpointMap.TokenPath)).IsEqualTo(1);
        using HttpResponseMessage tokenB = await GetAsync(app, "/token", "b.localhost");
        using JsonDocument tokenBody = JsonDocument.Parse(await tokenB.Content.ReadAsStringAsync(ct));
        await Assert.That(tokenBody.RootElement.GetProperty("token").GetString()).IsEqualTo("mock-copilot-b");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task StartupInitializesEachTokenAndCatalogOnce(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        foreach (string account in new[] { "a", "b" })
        {
            await Assert.That(app.Mock.Control.GetAccountPathCount(account, MockEndpointMap.TokenPath)).IsEqualTo(1)
                .Because(account);
            await Assert.That(app.Mock.Control.GetAccountPathCount(account, MockEndpointMap.ModelsPath)).IsEqualTo(1)
                .Because(account);
            await Assert.That(app.Table.Runtimes[account].Bearer.CurrentToken).IsNotNull().Because(account);
            await Assert.That(app.Table.Runtimes[account].Catalog.IsLoaded).IsTrue().Because(account);
        }

        await Assert.That(app.Table.Runtimes["a"].Catalog.IsLoaded).IsTrue();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["a"].Catalog, app.Table.Runtimes["b"].Catalog)).IsFalse();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["a"].Bearer, app.Table.Runtimes["b"].Bearer)).IsFalse();
        await Assert.That(ReferenceEquals(app.Table.Runtimes["a"].Queue, app.Table.Runtimes["b"].Queue)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task HealthReflectsTheSelectedTokenAndCatalog(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        foreach (string host in new[] { "a.localhost", "b.localhost" })
        {
            using HttpResponseMessage response = await GetAsync(app, "/health", host);
            string body = await response.Content.ReadAsStringAsync(ct);
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(host);
            await Assert.That(root.GetProperty("status").GetString()).IsEqualTo("ok").Because(host);
            await Assert.That(root.GetProperty("copilotToken").GetBoolean()).IsTrue().Because(host);
            await Assert.That(root.GetProperty("modelsLoaded").GetBoolean()).IsTrue().Because(host);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task TokenEndpointReturnsTheSelectedCopilotToken(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(Accounts());
        using HttpResponseMessage a = await GetAsync(app, "/token", "a.localhost");
        using HttpResponseMessage b = await GetAsync(app, "/token", "b.localhost");
        using JsonDocument aBody = JsonDocument.Parse(await a.Content.ReadAsStringAsync(ct));
        using JsonDocument bBody = JsonDocument.Parse(await b.Content.ReadAsStringAsync(ct));

        await Assert.That(aBody.RootElement.GetProperty("token").GetString()).IsEqualTo("mock-copilot-a");
        await Assert.That(bBody.RootElement.GetProperty("token").GetString()).IsEqualTo("mock-copilot-b");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task AdmissionObserversAndSnapshotsArePerAccount(CancellationToken ct)
    {
        var scriptA = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal)
        {
            [ChatPath] =
            [
                new MockScriptStep(
                    Status: 429,
                    Headers: new Dictionary<string, string>(StringComparer.Ordinal) { ["retry-after"] = "300" }),
            ],
        };
        IReadOnlyList<MockAccount> accounts =
        [
            RoutedHostApp.Account("a", script: scriptA),
            RoutedHostApp.Account("b"),
        ];
        var observer = new IsolationRecordingObserver();
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            accounts,
            configureBuilder: builder => builder.Services.AddSingleton<IUpstreamAdmissionObserver>(observer));

        using (HttpResponseMessage cooled = await PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a")))
        {
            await Assert.That((int)cooled.StatusCode).IsEqualTo(429);
        }

        using (HttpResponseMessage normal = await PostJsonAsync(app, ChatPath, "b.localhost", ChatBody("model-b")))
        {
            await Assert.That((int)normal.StatusCode).IsEqualTo(200);
        }

        AdmissionEvent[] events = [.. observer.Events];
        await Assert.That(events.Any(item => item.EffectiveModel == "model-a")).IsTrue();
        await Assert.That(events.Any(item => item.EffectiveModel == "model-b")).IsTrue();
        await Assert.That(app.Table.Runtimes["a"].Queue.Snapshot().AccountCooldown).IsTrue();
        await Assert.That(app.Table.Runtimes["b"].Queue.Snapshot().AccountCooldown).IsFalse();
        await Assert.That(app.Table.Runtimes["a"].Queue.Snapshot().ModelCooldowns).IsEqualTo(0);
        await Assert.That(ReferenceEquals(app.Table.Runtimes["a"].Queue, app.Table.Runtimes["b"].Queue)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task ManualApprovalGateIsSharedAcrossRuntimes(CancellationToken ct)
    {
        var console = new ApprovingConsole();
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            Accounts(),
            manual: true,
            configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console));

        Task<HttpResponseMessage> first = PostJsonAsync(app, ChatPath, "a.localhost", ChatBody("model-a"));
        Task<HttpResponseMessage> second = PostJsonAsync(app, ChatPath, "b.localhost", ChatBody("model-b"));
        using HttpResponseMessage firstResponse = await first.WaitAsync(ct);
        using HttpResponseMessage secondResponse = await second.WaitAsync(ct);

        await Assert.That((int)firstResponse.StatusCode).IsEqualTo(200);
        await Assert.That((int)secondResponse.StatusCode).IsEqualTo(200);
        await Assert.That(console.Prompts).IsEqualTo(2);
        await Assert.That(app.Table.Runtimes["a"].Guard).IsNotNull();
        var firstGuard = (RequestGuardChain)app.Table.Runtimes["a"].Guard!;
        var secondGuard = (RequestGuardChain)app.Table.Runtimes["b"].Guard!;
        await Assert.That(firstGuard.ApprovalGate).IsNotNull();
        await Assert.That(ReferenceEquals(
            firstGuard.ApprovalGate,
            secondGuard.ApprovalGate)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed record IsolationCaptureEntry(string Path, string? Account, bool CredentialsValid);

    private sealed class IsolationRecordingObserver : IUpstreamAdmissionObserver
    {
        public ConcurrentQueue<AdmissionEvent> Events { get; } = new();

        public TaskCompletionSource<AdmissionEvent> QueuedA { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnEvent(AdmissionEvent admissionEvent)
        {
            Events.Enqueue(admissionEvent);
            if (admissionEvent.Kind == AdmissionEventKind.Queued && admissionEvent.EffectiveModel == "model-a")
            {
                QueuedA.TrySetResult(admissionEvent);
            }
        }
    }

    private sealed class ApprovingConsole : IApprovalConsole
    {
        private int _prompts;

        public int Prompts => Volatile.Read(ref _prompts);

        public IApprovalPrompt OpenPrompt()
        {
            Interlocked.Increment(ref _prompts);
            return new ApprovingPrompt();
        }

        private sealed class ApprovingPrompt : IApprovalPrompt
        {
            public bool Prompt(string text) => true;

            public ValueTask<ApprovalInput> ReadAsync(CancellationToken cancellationToken) =>
                ValueTask.FromResult(ApprovalInput.Key(ConsoleKey.Y, 'y'));

            public void Dispose()
            {
            }
        }
    }
}
