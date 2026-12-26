using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

/// <summary>
/// The capture mock's listed/unlisted rule: `GET /` and `HEAD /` with no query string are the listed root
/// probes (2026-12-24 operator decision); every other non-Messages request is answered 404 and recorded with
/// `served: false`, which aborts the capture.
/// </summary>
public sealed class CaptureMockExceptionTests
{
    private const string CountTokensPath = "/v1/messages/count_tokens";

    public static IEnumerable<(string Method, string Path, string Recorded)> UnlistedCases() =>
    [
        ("HEAD", "/x", "/x"),
        ("GET", "/x", "/x"),
        ("POST", "/", "/"),
        ("GET", "/?x=1", "/?x=1"),
        ("HEAD", "/?x=1", "/?x=1"),
        ("GET", "//", "//"),
        ("GET", "/./", "/./"),
        ("HEAD", "/x/..", "/x/.."),
        ("get", "/", "/"),
        ("head", "/", "/"),
        ("GET", "/v1/models", "/v1/models"),
        ("PUT", "/v1/messages", "/v1/messages"),
    ];

    [Test, Timeout(10_000)]
    public async Task GetRootIsServedAndCountedButNotRecorded(CancellationToken ct)
    {
        await using CaptureMockRun run = await CaptureMockRun.StartAsync(ct);
        using var client = new HttpClient();
        using HttpResponseMessage response = await client.GetAsync(new Uri(run.Url + "/"), ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.ToString()).IsEqualTo("text/plain; charset=utf-8");
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEmpty();
        await Assert.That(run.CaptureLines()).IsEmpty();

        using JsonDocument ignored = run.ReadIgnored();
        JsonElement entry = ignored.RootElement.GetProperty("ignored")[0];
        await Assert.That(entry.GetProperty("method").GetString()).IsEqualTo("GET");
        await Assert.That(entry.GetProperty("path").GetString()).IsEqualTo("/");
        await Assert.That(entry.GetProperty("count").GetInt32()).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task HeadRootIsServedAndCountedSeparatelyButNotRecorded(CancellationToken ct)
    {
        await using CaptureMockRun run = await CaptureMockRun.StartAsync(ct);
        await Assert.That(await run.SendAsync("GET", "/", ct)).IsEqualTo(200);
        string head = await run.SendRawAsync("HEAD", "/", ct);
        await Assert.That(head.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)).IsTrue().Because(head);
        await Assert.That(head.Contains("text/plain; charset=utf-8", StringComparison.OrdinalIgnoreCase)).IsTrue().Because(head);
        await Assert.That(await run.SendAsync("HEAD", "/", ct)).IsEqualTo(200);
        await Assert.That(run.CaptureLines()).IsEmpty();

        using JsonDocument ignored = run.ReadIgnored();
        JsonElement entries = ignored.RootElement.GetProperty("ignored");
        await Assert.That(entries.GetArrayLength()).IsEqualTo(2);
        await Assert.That(entries[0].GetProperty("method").GetString()).IsEqualTo("GET");
        await Assert.That(entries[0].GetProperty("count").GetInt32()).IsEqualTo(1);
        await Assert.That(entries[1].GetProperty("method").GetString()).IsEqualTo("HEAD");
        await Assert.That(entries[1].GetProperty("count").GetInt32()).IsEqualTo(2);
    }

    [Test, MethodDataSource(nameof(UnlistedCases)), Timeout(10_000)]
    public async Task UnlistedRequestsAreRecordedUnservedAndNotCounted(string method, string path, string recorded, CancellationToken ct)
    {
        await using CaptureMockRun run = await CaptureMockRun.StartAsync(ct);
        int status = await run.SendAsync(method, path, ct);

        await Assert.That(status).IsEqualTo(404);

        JsonElement[] lines = run.CaptureLines();
        await Assert.That(lines.Length).IsEqualTo(1);
        await Assert.That(lines[0].GetProperty("method").GetString()).IsEqualTo(method);
        await Assert.That(lines[0].GetProperty("path").GetString()).IsEqualTo(recorded);
        await Assert.That(lines[0].GetProperty("served").GetBoolean()).IsFalse();
        await Assert.That(lines[0].TryGetProperty(MockCaptureWriter.BodyKey, out _)).IsFalse();
        await Assert.That(File.Exists(Path.Combine(run.CaptureDirectory, "ignored.json"))).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesAndCountTokensAreServedAndRecorded(CancellationToken ct)
    {
        await using CaptureMockRun run = await CaptureMockRun.StartAsync(ct);
        int messages = await run.SendAsync("POST", MockEndpointMap.MessagesPath, ct, CaptureMockRun.ToolRequestBody);
        int countTokens = await run.SendAsync("POST", CountTokensPath, ct, CaptureMockRun.ToolRequestBody);

        await Assert.That(messages).IsEqualTo(200);
        await Assert.That(countTokens).IsEqualTo(200);

        JsonElement[] lines = run.CaptureLines();
        await Assert.That(lines.Length).IsEqualTo(2);
        await Assert.That(lines.All(static line => line.GetProperty("served").GetBoolean())).IsTrue();
        await Assert.That(lines[0].GetProperty("path").GetString()).IsEqualTo(MockEndpointMap.MessagesPath);
        await Assert.That(lines[1].GetProperty("path").GetString()).IsEqualTo(CountTokensPath);
        await Assert.That(lines[0].GetProperty(MockCaptureWriter.BodyKey).GetString()).IsEqualTo(CaptureMockRun.ToolRequestBody);
        await Assert.That(File.Exists(Path.Combine(run.CaptureDirectory, "ignored.json"))).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RootProbeRequiresNoQueryAndExactRootPathAndRawTarget(CancellationToken ct)
    {
        _ = ct;
        await Assert.That(MockMessagesScript.Serves("GET", "/", "/", hasQuery: true)).IsFalse()
            .Because("the query-string check rejects a query even when path and raw target are both root");
        await Assert.That(MockMessagesScript.Serves("HEAD", "/x", "/", hasQuery: false)).IsFalse()
            .Because("HEAD /x must stay unlisted on the path check even when the raw target is root");
    }

    private sealed class CaptureMockRun : IAsyncDisposable
    {
        public const string ToolRequestBody =
            """
            {"model":"claude-sonnet-5","max_tokens":64,"stream":true,
             "messages":[{"role":"user","content":[{"type":"text","text":"Read src/main.cs and summarize what it prints in one sentence."}]}]}
            """;

        private readonly WebApplication _app;
        private readonly string _root;

        private CaptureMockRun(WebApplication app, string root, string url)
        {
            _app = app;
            _root = root;
            Url = url;
        }

        public string Url { get; }

        public string CaptureDirectory => Path.Combine(_root, "capture");

        public static async Task<CaptureMockRun> StartAsync(CancellationToken ct)
        {
            string root = Path.Combine(Path.GetTempPath(), "ghcp-capture-mock-" + Guid.NewGuid().ToString("N"));
            string capture = Path.Combine(root, "capture");
            Directory.CreateDirectory(capture);
            var options = new MockUpstreamOptions
            {
                Port = 0,
                ScenariosDirectory = HostFixture.ScenariosDirectory(),
                MessagesScriptPath = ScriptPath(),
                CaptureDirectory = capture,
            };

            WebApplication app = MockUpstreamApplication.Create(options, configureBuilder: null);
            await app.StartAsync(ct);
            string url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();
            return new CaptureMockRun(app, root, url);
        }

        /// <summary>The committed capture script: the mock must parse it before any capture run does.</summary>
        private static string ScriptPath()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(
                    directory.FullName, "tests", "Ghcp.CodecTests", "Fixtures", "Corpus", "capture", "response-script.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            throw new FileNotFoundException("capture/response-script.json was not found above the test output.");
        }

        /// <summary>
        /// Sends the request line verbatim over a loopback socket: `HttpClient` maps a known method to its
        /// canonical casing, and the mock's rule is case-sensitive on purpose.
        /// </summary>
        public async Task<int> SendAsync(string method, string path, CancellationToken ct, string? body = null)
        {
            string text = await SendRawAsync(method, path, ct, body);
            int first = text.IndexOf(' ');
            int second = text.IndexOf(' ', first + 1);
            return int.Parse(text.AsSpan(first + 1, second - first - 1), CultureInfo.InvariantCulture);
        }

        /// <summary>The whole response head plus body, for header assertions.</summary>
        public async Task<string> SendRawAsync(string method, string path, CancellationToken ct, string? body = null)
        {
            var uri = new Uri(Url);
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, ct);
            await using NetworkStream stream = client.GetStream();
            byte[] content = body is null ? [] : Encoding.UTF8.GetBytes(body);
            var head = new StringBuilder($"{method} {path} HTTP/1.1\r\nHost: {uri.Authority}\r\nConnection: close\r\n");
            if (body is not null)
            {
                head.Append("Content-Type: application/json\r\nContent-Length: ")
                    .Append(content.Length.ToString(CultureInfo.InvariantCulture))
                    .Append("\r\n");
            }

            head.Append("\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), ct);
            if (body is not null)
            {
                await stream.WriteAsync(content, ct);
            }

            using var response = new MemoryStream();
            await stream.CopyToAsync(response, ct);
            return Encoding.Latin1.GetString(response.ToArray());
        }

        public JsonElement[] CaptureLines()
        {
            if (!Directory.Exists(CaptureDirectory))
            {
                return [];
            }

            string[] files = Directory.GetFiles(CaptureDirectory, "*.jsonl");
            if (files.Length == 0)
            {
                return [];
            }

            string[] lines = File.ReadAllLines(files.Order(StringComparer.Ordinal).Last());
            return lines.Where(static line => line.Length > 0)
                .Select(static line => JsonElement.Parse(line))
                .ToArray();
        }

        public JsonDocument ReadIgnored() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(CaptureDirectory, "ignored.json")));

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }
}
