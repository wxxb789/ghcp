using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class ChatForwardingTests
{
    [Test]
    [Arguments("/chat/completions")]
    [Arguments("/v1/chat/completions")]
    public async Task NonStreamForwardingIsByteEqual(string path)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "response.json"));

        using HttpResponseMessage response = await PostAsync(app.Client, path, requestBytes);
        byte[] actual = await response.Content.ReadAsByteArrayAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
        await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    [Arguments("/chat/completions")]
    [Arguments("/v1/chat/completions")]
    public async Task StreamForwardingIsByteEqual(string path)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "request.json"));
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "response.sse"));

        using HttpResponseMessage response = await PostAsync(app.Client, path, requestBytes);
        byte[] actual = await response.Content.ReadAsByteArrayAsync();

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(actual).EndsWith("data: [DONE]\n\n", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task FirstStreamFrameIsForwardedBeforeTheUpstreamFinishes()
    {
        await using TestApp app = await HostFixture.StartAsync(holdStream: true);
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "request.json"));
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s2", "response.sse"));

        using HttpResponseMessage response = await PostAsync(app.Client, "/chat/completions", requestBytes);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);

        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync();
            byte[] firstFrame = await ReadFirstFrameAsync(stream);

            await Assert.That(firstFrame.Length).IsGreaterThan(0);
            await Assert.That(Encoding.UTF8.GetString(firstFrame).StartsWith("data: ", StringComparison.Ordinal)).IsTrue();

            app.Gate.Release();

            using var body = new MemoryStream();
            body.Write(firstFrame);
            await stream.CopyToAsync(body);

            await Assert.That(body.ToArray().AsSpan().SequenceEqual(expected)).IsTrue();
        }
        finally
        {
            app.Gate.Release();
        }
    }

    [Test]
    public async Task RequestBytesReachTheUpstreamUnchanged()
    {
        string captureDirectory = NewTempDirectory();

        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: captureDirectory);
            byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));

            using HttpResponseMessage response = await PostAsync(app.Client, "/chat/completions", requestBytes);

            await Assert.That((int)response.StatusCode).IsEqualTo(200);

            var bodies = new List<string>();

            foreach (CaptureEntry entry in ReadCapture(captureDirectory))
            {
                if (entry.Path == "/chat/completions")
                {
                    bodies.Add(entry.Body);
                }
            }

            await Assert.That(bodies.Count).IsEqualTo(1);
            await Assert.That(bodies[0]).IsEqualTo(Encoding.UTF8.GetString(requestBytes));
        }
        finally
        {
            DeleteDirectory(captureDirectory);
        }
    }

    [Test]
    public async Task ExchangeRunsOnceAndEveryUpstreamCallCarriesTheCopilotHeaders()
    {
        string captureDirectory = NewTempDirectory();

        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: captureDirectory);
            byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));

            for (int i = 0; i < 3; i++)
            {
                using HttpResponseMessage response = await PostAsync(app.Client, "/chat/completions", requestBytes);
                await Assert.That((int)response.StatusCode).IsEqualTo(200);
            }

            List<CaptureEntry> entries = ReadCapture(captureDirectory);
            List<CaptureEntry> tokenCalls = entries.Where(entry => entry.Path == "/copilot_internal/v2/token").ToList();
            List<CaptureEntry> chatCalls = entries.Where(entry => entry.Path == "/chat/completions").ToList();

            await Assert.That(tokenCalls.Count).IsEqualTo(1);
            await Assert.That(tokenCalls[0].CredentialsValid).IsTrue();
            await Assert.That(tokenCalls[0].Headers.Contains("authorization")).IsTrue();

            await Assert.That(chatCalls.Count).IsEqualTo(3);

            foreach (CaptureEntry call in chatCalls)
            {
                await Assert.That(call.CredentialsValid).IsTrue();
                await Assert.That(call.Headers.Contains("authorization")).IsTrue();
                await Assert.That(call.Headers.Contains("copilot-integration-id")).IsTrue();
                await Assert.That(call.Headers.Contains("editor-version")).IsTrue();
            }

            string captured = string.Concat(
                Directory.GetFiles(captureDirectory, "*.jsonl").Select(File.ReadAllText));

            await Assert.That(captured.Contains(MockExpectations.CopilotBearer, StringComparison.Ordinal)).IsFalse();
            await Assert.That(captured.Contains(MockExpectations.GitHubToken, StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            DeleteDirectory(captureDirectory);
        }
    }

    private static async Task<byte[]> ReadFirstFrameAsync(Stream stream)
    {
        using var collected = new MemoryStream();
        var buffer = new byte[4096];

        while (true)
        {
            int read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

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

    private sealed record CaptureEntry(string Path, string Body, bool CredentialsValid, HashSet<string> Headers);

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

                foreach (JsonElement header in root.GetProperty("headers").EnumerateArray())
                {
                    headers.Add(header.GetString()!);
                }

                entries.Add(new CaptureEntry(
                    root.GetProperty("path").GetString()!,
                    root.GetProperty("body").GetString()!,
                    root.GetProperty("credentialsValid").GetBoolean(),
                    headers));
            }
        }

        return entries;
    }

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ghcp-hosttests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }
}
