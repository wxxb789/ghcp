using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class FailedPayloadDumpRouteTests
{
    private const string UpstreamUrl = "http://127.0.0.1:1";
    private const string ResponsesPath = "/v1/responses";
    private const string HeaderMarker = "dump-test-header-only-value";
    private const string ResponseHeaderMarker = "dump-test-response-header-only-value";
    private const string ErrorMessage = "upstream rejected the fixture";
    private const string UpstreamError = """{"error":{"message":"upstream rejected the fixture","type":"invalid_request_error"}}""";
    private const string NativeRequest = """{"model":"gpt-4.1","input":"dump test input","store":false,"stream":false}""";
    private const string StoreRequested = """{"model":"gpt-4.1","input":"dump test input","store":true,"stream":false}""";
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 34, 56, 789, TimeSpan.Zero);

    [Test, Timeout(10_000)]
    public async Task EnabledNativeResponses400WritesReferenceShapeWithoutHeaders(CancellationToken ct)
    {
        DumpRun run = await RunAsync(ct, flag: true);
        await AssertNative400Async(run);
        await Assert.That(run.Body).IsEqualTo(UpstreamError);
        (string name, string contents) = run.Dumps.Single();
        await Assert.That(name).IsEqualTo("400-2026-12-28T12-34-56-789Z.json");
        await Assert.That(contents).StartsWith("{\n  \"timestamp\": ");
        await Assert.That(contents).EndsWith("\n}\n");
        await Assert.That(contents).DoesNotContain("\"headers\"");
        await Assert.That(contents).DoesNotContain(HeaderMarker);
        await Assert.That(contents).DoesNotContain(ResponseHeaderMarker);
        await Assert.That(contents).DoesNotContain(MockCredentials.GitHubToken);
        await Assert.That(contents).DoesNotContain(MockCredentials.CopilotBearer);
        using JsonDocument dump = JsonDocument.Parse(contents);
        JsonElement root = dump.RootElement;
        await Assert.That(string.Join(',', root.EnumerateObject().Select(static property => property.Name)))
            .IsEqualTo("timestamp,error,payload");
        await Assert.That(root.GetProperty("timestamp").GetString()).IsEqualTo("2026-12-28T12:34:56.789Z");
        JsonElement error = root.GetProperty("error");
        await Assert.That(string.Join(',', error.EnumerateObject().Select(static property => property.Name)))
            .IsEqualTo("status,message");
        await Assert.That(error.GetProperty("status").GetInt32()).IsEqualTo(400);
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(ErrorMessage);
        using JsonDocument upstream = JsonDocument.Parse(run.Sent.Single().Body);
        await Assert.That(JsonElement.DeepEquals(root.GetProperty("payload"), upstream.RootElement)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task DumpMatchesShapedUpstreamRequestRatherThanRawClientBody(CancellationToken ct)
    {
        DumpRun run = await RunAsync(ct, flag: true, body: StoreRequested);
        await AssertNative400Async(run);
        using JsonDocument dump = JsonDocument.Parse(run.Dumps.Single().Contents);
        using JsonDocument upstream = JsonDocument.Parse(run.Sent.Single().Body);
        JsonElement payload = dump.RootElement.GetProperty("payload");
        await Assert.That(payload.GetProperty("store").GetBoolean()).IsFalse();
        await Assert.That(JsonElement.DeepEquals(payload, upstream.RootElement)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task EnvOneEnablesDump(CancellationToken ct) => await AssertEnvAsync("1", enabled: true, ct);

    [Test, Timeout(10_000)]
    public async Task EnvUppercaseTrueEnablesDump(CancellationToken ct) => await AssertEnvAsync("TRUE", enabled: true, ct);

    [Test, Timeout(10_000)]
    public async Task EnvYesDoesNotEnableDump(CancellationToken ct) => await AssertEnvAsync("yes", enabled: false, ct);

    [Test, Timeout(10_000)]
    public async Task EnvZeroDoesNotEnableDump(CancellationToken ct) => await AssertEnvAsync("0", enabled: false, ct);

    [Test, Timeout(10_000)]
    public async Task UnsetEnvDoesNotEnableDump(CancellationToken ct) => await AssertEnvAsync(null, enabled: false, ct);

    [Test, Timeout(10_000)]
    public async Task FalseFlagDoesNotOverrideTrueEnv(CancellationToken ct)
    {
        DumpRun run = await RunAsync(ct, flag: false, env: "true");
        await AssertNative400Async(run);
        await Assert.That(run.Dumps.Length).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task TrueFlagOverridesFalseEnv(CancellationToken ct)
    {
        DumpRun run = await RunAsync(ct, flag: true, env: "false");
        await AssertNative400Async(run);
        await Assert.That(run.Dumps.Length).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task ChatAndTranslatedResponsesRequestsDoNotDump(CancellationToken ct)
    {
        const string chat = """{"model":"gpt-4.1","messages":[{"role":"user","content":"hello"}],"stream":false}""";
        const string translated = """{"model":"claude-sonnet-5","store":false,"stream":false,"input":[{"type":"message","role":"user","content":"hello"}]}""";

        DumpRun direct = await RunAsync(ct, flag: true, path: "/v1/chat/completions", body: chat);
        DumpRun bridge = await RunAsync(ct, flag: true, body: translated, bridge: true);
        foreach (DumpRun run in new[] { direct, bridge })
        {
            await Assert.That(run.Status).IsEqualTo(HttpStatusCode.BadRequest).Because(run.Body);
            await Assert.That(run.Sent.Single().Path).IsEqualTo(MockEndpointMap.ChatPath);
            await Assert.That(run.Dumps).IsEmpty();
        }
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesFailuresOtherThan400DoNotDump(CancellationToken ct)
    {
        foreach (HttpStatusCode status in new[]
        {
            HttpStatusCode.Unauthorized, HttpStatusCode.NotFound,
            HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError,
        })
        {
            DumpRun run = await RunAsync(ct, flag: true, upstreamStatus: status);
            await Assert.That(run.Status).IsEqualTo(status).Because(run.Body);
            await Assert.That(run.Sent.Length).IsGreaterThan(0);
            await Assert.That(run.Sent.All(static request => request.Path == MockEndpointMap.ResponsesPath)).IsTrue();
            await Assert.That(run.Dumps).IsEmpty().Because($"upstream returned {(int)status}");
        }
    }

    [Test, Timeout(10_000)]
    public async Task LocalResponsesValidation400DoesNotDump(CancellationToken ct)
    {
        DumpRun run = await RunAsync(ct, flag: true, body: "{not JSON");
        await Assert.That(run.Status).IsEqualTo(HttpStatusCode.BadRequest).Because(run.Body);
        await Assert.That(run.Sent).IsEmpty();
        await Assert.That(run.Dumps).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task NonJsonUpstreamResponseUsesDefaultDumpMessage(CancellationToken ct)
    {
        DumpRun run = await RunAsync(ct, flag: true, upstreamJson: false);
        await AssertNative400Async(run);
        using JsonDocument dump = JsonDocument.Parse(run.Dumps.Single().Contents);
        await Assert.That(dump.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Failed to create responses");
    }

    [Test, Timeout(10_000)]
    public async Task DumpWriteFailureDoesNotChangeClientStatusOrBody(CancellationToken ct)
    {
        DumpRun disabled = await RunAsync(ct);
        using var logs = new CapturingLoggerProvider();
        DumpRun blocked = await RunAsync(ct, flag: true, blockDumpDirectory: true, logs: logs);
        await AssertNative400Async(disabled);
        await AssertNative400Async(blocked);
        await Assert.That(blocked.Status).IsEqualTo(disabled.Status);
        await Assert.That(blocked.Body).IsEqualTo(disabled.Body);
        await Assert.That(blocked.Dumps).IsEmpty();
        await Assert.That(blocked.BlockingFile).IsEqualTo("not a directory");
        await Assert.That(logs.Records.Any(static log => log.Level == LogLevel.Warning
            && log.Message.StartsWith("Failed payload dump skipped: ", StringComparison.Ordinal))).IsTrue();
    }

    private static async Task AssertEnvAsync(string? env, bool enabled, CancellationToken ct)
    {
        DumpRun run = await RunAsync(ct, env: env);
        await AssertNative400Async(run);
        await Assert.That(run.Dumps.Length).IsEqualTo(enabled ? 1 : 0);
    }

    private static async Task AssertNative400Async(DumpRun run)
    {
        await Assert.That(run.Status).IsEqualTo(HttpStatusCode.BadRequest).Because(run.Body);
        await Assert.That(run.Sent.Single().Path).IsEqualTo(MockEndpointMap.ResponsesPath);
    }

    private static async Task<DumpRun> RunAsync(
        CancellationToken ct,
        bool flag = false,
        string? env = null,
        string path = ResponsesPath,
        string body = NativeRequest,
        HttpStatusCode upstreamStatus = HttpStatusCode.BadRequest,
        bool bridge = false,
        bool upstreamJson = true,
        bool blockDumpDirectory = false,
        CapturingLoggerProvider? logs = null)
    {
        string home = Directory.CreateTempSubdirectory("ghcp-dump-routes-").FullName;
        try
        {
            if (bridge)
            {
                await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"responsesChatCompletionsFallback":true}""");
            }

            string directory = Path.Combine(home, "dumps");
            if (blockDumpDirectory)
            {
                await File.WriteAllTextAsync(directory, "not a directory", ct);
            }

            var sent = new ConcurrentQueue<SentRequest>();
            var bound = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var options = new StartCommandOptions("127.0.0.1", null, MockCredentials.GitHubToken, UpstreamUrl, UpstreamUrl)
            {
                BindEphemeralPort = url => bound.TrySetResult(url),
                DumpFailedPayloads = flag,
                UpstreamQueueMaxRetries = "0",
                PrimaryHandlerFactory = CreateUpstream,
                ConfigureServices = services =>
                {
                    services.RemoveAll<IAppDataLocation>();
                    services.AddSingleton<IAppDataLocation>(new DumpAppDataLocation(home));
                    if (logs is not null)
                    {
                        services.AddLogging(logging => logging.AddProvider(logs));
                    }
                },
            };
            var environment = AccountMigrationStartFixture.Environment(home,
                extra: env is null ? null : new() { ["DUMP_FAILED_PAYLOADS"] = env });
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var output = new StringWriter();
            using var error = new StringWriter();
            Task<int> startup = StartCommand.RunAsync(options, environment, new FakeTimeProvider(Now), output, error,
                stopping.Token, bootstrapPrimaryHandlerFactory: CreateUpstream);
            try
            {
                Task completed = await Task.WhenAny(bound.Task, startup).WaitAsync(ct);
                if (completed == startup)
                {
                    throw new InvalidOperationException($"Start exited before binding ({await startup}): {error}");
                }

                using var handler = new SocketsHttpHandler { UseProxy = false };
                OutboundGuard.Configure(handler);
                using var client = new HttpClient(handler);
                using var request = new HttpRequestMessage(HttpMethod.Post, await bound.Task + path)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                request.Headers.Add("X-Test-Dump-Marker", HeaderMarker);
                using HttpResponseMessage response = await client.SendAsync(request, ct);
                string responseBody = await response.Content.ReadAsStringAsync(ct);
                string[] names = Directory.Exists(directory) ? Directory.GetFiles(directory) : [];
                var dumps = new (string Name, string Contents)[names.Length];
                for (int index = 0; index < names.Length; index++)
                {
                    dumps[index] = (Path.GetFileName(names[index]), await File.ReadAllTextAsync(names[index], ct));
                }

                string? blockingFile = blockDumpDirectory ? await File.ReadAllTextAsync(directory, ct) : null;
                return new DumpRun(response.StatusCode, responseBody, sent.ToArray(), dumps, blockingFile);
            }
            finally
            {
                await stopping.CancelAsync();
                await startup.WaitAsync(ct);
            }

            HttpMessageHandler CreateUpstream() => new DelegateHttpHandler(async (request, token) =>
            {
                string requestPath = request.RequestUri!.AbsolutePath;
                switch (requestPath)
                {
                    case MockEndpointMap.TokenPath:
                        long expiresAt = Now.AddHours(1).ToUnixTimeSeconds();
                        return Json($$"""{"token":"{{MockCredentials.CopilotBearer}}","expires_at":{{expiresAt}},"refresh_in":1500,"endpoints":{"api":"{{UpstreamUrl}}"} }""");
                    case MockEndpointMap.ModelsPath:
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(MockEndpointMap.ModelsBody) { Headers = { ContentType = new("application/json") } },
                        };
                    case MockEndpointMap.UserPath:
                        return Json("""{"login":"mock-user"}""");
                    case MockEndpointMap.ResponsesPath:
                    case MockEndpointMap.ChatPath:
                        sent.Enqueue(new SentRequest(requestPath, await request.Content!.ReadAsStringAsync(token)));
                        var response = new HttpResponseMessage(upstreamStatus)
                        {
                            Content = upstreamJson
                                ? new StringContent(UpstreamError, Encoding.UTF8, "application/json")
                                : new StringContent("plain upstream failure", Encoding.UTF8, "text/plain"),
                        };
                        response.Headers.Add("X-Request-Id", ResponseHeaderMarker);
                        return response;
                    default:
                        throw new InvalidOperationException($"Unexpected upstream path: {requestPath}");
                }
            });
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed record SentRequest(string Path, string Body);

    private sealed record DumpRun(HttpStatusCode Status, string Body, SentRequest[] Sent,
        (string Name, string Contents)[] Dumps, string? BlockingFile);

    private sealed class DumpAppDataLocation(string home) : IAppDataLocation
    {
        public string GetAppDirectory() => home;

        public string GetGhcProxyDirectory() => Path.Combine(home, "ghc-proxy");
    }
}
