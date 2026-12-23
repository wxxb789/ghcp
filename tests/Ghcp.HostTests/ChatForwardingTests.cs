using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class ChatForwardingTests
{
    // The client identity set every upstream call carries (goal 0001 scope: "editor/integration headers").
    private static readonly string[] ClientIdentityHeaders =
    [
        "editor-version",
        "editor-plugin-version",
        "user-agent",
        "x-github-api-version",
        "x-vscode-user-agent-library-version",
    ];

    private static readonly string[] CopilotChatOnlyHeaders = ["copilot-integration-id", "openai-intent", "x-request-id"];

    [Test, Timeout(10_000)]
    [Arguments("/chat/completions")]
    [Arguments("/v1/chat/completions")]
    public async Task NonStreamForwardingIsByteEqual(string path, CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "response.json"), ct);

        using HttpResponseMessage response = await PostChatAsync(app.Client, path, requestBytes, ct);
        byte[] actual = await response.Content.ReadAsByteArrayAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
        await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments("/chat/completions")]
    [Arguments("/v1/chat/completions")]
    public async Task StreamForwardingIsByteEqual(string path, CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "response.sse"), ct);

        using HttpResponseMessage response = await PostChatAsync(app.Client, path, requestBytes, ct);
        byte[] actual = await response.Content.ReadAsByteArrayAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(actual).EndsWith("data: [DONE]\n\n", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task FirstStreamFrameIsForwardedBeforeTheUpstreamFinishes(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(holdStream: true);
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "request.json"), ct);
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "response.sse"), ct);

        using HttpResponseMessage response = await PostChatAsync(app.Client, "/chat/completions", requestBytes, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);

        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            byte[] firstFrame = await ReadFirstFrameAsync(stream, ct);

            await Assert.That(firstFrame.Length).IsGreaterThan(0);
            await Assert.That(Encoding.UTF8.GetString(firstFrame).StartsWith("data: ", StringComparison.Ordinal)).IsTrue();

            app.Gate.Release();

            using var body = new MemoryStream();
            body.Write(firstFrame);
            await stream.CopyToAsync(body, ct);

            await Assert.That(body.ToArray().AsSpan().SequenceEqual(expected)).IsTrue();
        }
        finally
        {
            app.Gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task RequestBytesReachTheUpstreamShaped(CancellationToken ct)
    {
        string captureDirectory = HostFixture.NewTempDirectory("ghcp-chat");

        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: captureDirectory);
            byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"), ct);

            using HttpResponseMessage response = await PostChatAsync(app.Client, "/chat/completions", requestBytes, ct);

            await Assert.That((int)response.StatusCode).IsEqualTo(200);

            var bodies = new List<string>();

            foreach (CaptureEntry entry in ReadCapture(captureDirectory))
            {
                if (entry.Path == "/chat/completions")
                {
                    bodies.Add(entry.Body);
                }
            }

            byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "upstream.chat.json"), ct);

            await Assert.That(bodies.Count).IsEqualTo(1);
            using JsonDocument actualDocument = JsonDocument.Parse(bodies[0]);
            using JsonDocument expectedDocument = JsonDocument.Parse(expected);
            await Assert.That(CanonicalEqual(actualDocument.RootElement, expectedDocument.RootElement))
                .IsTrue()
                .Because($"actual {bodies[0]} expected {Encoding.UTF8.GetString(expected)}");

            CaptureEntry chat = ReadCapture(captureDirectory).Single(entry => entry.Path == MockEndpointMap.ChatPath);
            await Assert.That(chat.HeaderValues["x-initiator"]).IsEqualTo("agent");
            await Assert.That(chat.HeaderValues["x-interaction-type"]).IsEqualTo("conversation-agent");
            await Assert.That(chat.Headers.Contains("x-interaction-id")).IsTrue();
        }
        finally
        {
            DeleteDirectory(captureDirectory);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ExchangeRunsOnceAndEveryUpstreamCallCarriesTheCopilotHeaders(CancellationToken ct)
    {
        string captureDirectory = HostFixture.NewTempDirectory("ghcp-chat");

        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: captureDirectory);
            byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"), ct);

            for (int i = 0; i < 3; i++)
            {
                using HttpResponseMessage response = await PostChatAsync(app.Client, "/chat/completions", requestBytes, ct);
                await Assert.That((int)response.StatusCode).IsEqualTo(200);
            }

            List<CaptureEntry> entries = ReadCapture(captureDirectory);
            List<CaptureEntry> tokenCalls = entries.Where(entry => entry.Path == MockEndpointMap.TokenPath).ToList();
            List<CaptureEntry> chatCalls = entries.Where(entry => entry.Path == MockEndpointMap.ChatPath).ToList();

            await Assert.That(tokenCalls.Count).IsEqualTo(1);
            await Assert.That(tokenCalls[0].CredentialsValid).IsTrue();
            await Assert.That(tokenCalls[0].Headers.Contains("authorization")).IsTrue();

            foreach (string header in ClientIdentityHeaders)
            {
                await Assert.That(tokenCalls[0].Headers.Contains(header)).IsTrue();
            }

            await Assert.That(chatCalls.Count).IsEqualTo(3);

            foreach (CaptureEntry call in chatCalls)
            {
                await Assert.That(call.CredentialsValid).IsTrue();
                await Assert.That(call.Headers.Contains("authorization")).IsTrue();

                foreach (string header in ClientIdentityHeaders)
                {
                    await Assert.That(call.Headers.Contains(header)).IsTrue();
                }

                foreach (string header in CopilotChatOnlyHeaders)
                {
                    await Assert.That(call.Headers.Contains(header)).IsTrue();
                }
            }

            string captured = string.Concat(
                Directory.GetFiles(captureDirectory, "*.jsonl").Select(File.ReadAllText));

            await Assert.That(captured.Contains(MockCredentials.CopilotBearer, StringComparison.Ordinal)).IsFalse();
            await Assert.That(captured.Contains(MockCredentials.GitHubToken, StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            DeleteDirectory(captureDirectory);
        }
    }

    private static async Task<HttpResponseMessage> PostChatAsync(HttpClient client, string path, byte[] body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<byte[]> ReadFirstFrameAsync(Stream stream, CancellationToken ct)
    {
        using var collected = new MemoryStream();
        var buffer = new byte[4096];

        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, ct);

            if (read == 0)
            {
                throw new InvalidOperationException("the upstream closed before the first frame arrived");
            }

            collected.Write(buffer, 0, read);
            byte[] bytes = collected.ToArray();
            int end = FindFrameEnd(bytes);

            if (end > 0)
            {
                return bytes[..end];
            }
        }
    }

    private static int FindFrameEnd(byte[] bytes)
    {
        for (int i = 0; i + 1 < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\n' && bytes[i + 1] == (byte)'\n')
            {
                return i + 2;
            }
        }

        return 0;
    }

    private sealed record CaptureEntry(string Path, string Body, bool CredentialsValid, HashSet<string> Headers, Dictionary<string, string> HeaderValues);

    private static List<CaptureEntry> ReadCapture(string captureDirectory)
    {
        var entries = new List<CaptureEntry>();

        foreach (string captureFile in Directory.GetFiles(captureDirectory, "*.jsonl"))
        {
            foreach (string line in File.ReadAllLines(captureFile))
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;

                var headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var headerValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (JsonElement header in root.GetProperty(MockCaptureWriter.HeadersKey).EnumerateArray())
                {
                    headers.Add(header.GetString()!);
                }

                if (root.TryGetProperty(MockCaptureWriter.HeaderValuesKey, out JsonElement values))
                {
                    foreach (JsonProperty property in values.EnumerateObject())
                    {
                        headerValues[property.Name] = property.Value.GetString()!;
                    }
                }

                entries.Add(new CaptureEntry(
                    root.GetProperty(MockCaptureWriter.PathKey).GetString()!,
                    root.GetProperty(MockCaptureWriter.BodyKey).GetString()!,
                    root.GetProperty(MockCaptureWriter.CredentialsValidKey).GetBoolean(),
                    headers,
                    headerValues));
            }
        }

        return entries;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static bool CanonicalEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        if (left.ValueKind == JsonValueKind.Object)
        {
            Dictionary<string, JsonElement> leftProperties = left.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
            Dictionary<string, JsonElement> rightProperties = right.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
            return leftProperties.Count == rightProperties.Count
                && leftProperties.All(pair => rightProperties.TryGetValue(pair.Key, out JsonElement other) && CanonicalEqual(pair.Value, other));
        }

        if (left.ValueKind == JsonValueKind.Array)
        {
            return left.GetArrayLength() == right.GetArrayLength()
                && left.EnumerateArray().Zip(right.EnumerateArray()).All(pair => CanonicalEqual(pair.First, pair.Second));
        }

        if (left.ValueKind == JsonValueKind.Number)
        {
            return left.TryGetDouble(out double leftNumber) && right.TryGetDouble(out double rightNumber)
                && (leftNumber == rightNumber || leftNumber.Equals(rightNumber));
        }

        if (left.ValueKind == JsonValueKind.String)
        {
            return left.GetString() == right.GetString();
        }

        return true;
    }

}
