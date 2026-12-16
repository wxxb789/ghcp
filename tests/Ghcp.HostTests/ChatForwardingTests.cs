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

    [Test]
    [Arguments("/chat/completions")]
    [Arguments("/v1/chat/completions")]
    public async Task NonStreamForwardingIsByteEqual(string path)
    {
        await using TestApp app = await HostFixture.StartAsync();
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"));
        byte[] expected = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "response.json"));

        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, path, requestBytes);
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

        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, path, requestBytes);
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

        using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/chat/completions", requestBytes);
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

            using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/chat/completions", requestBytes);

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
                using HttpResponseMessage response = await HostFixture.PostChatAsync(app.Client, "/chat/completions", requestBytes);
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

                foreach (JsonElement header in root.GetProperty(MockCaptureWriter.HeadersKey).EnumerateArray())
                {
                    headers.Add(header.GetString()!);
                }

                entries.Add(new CaptureEntry(
                    root.GetProperty(MockCaptureWriter.PathKey).GetString()!,
                    root.GetProperty(MockCaptureWriter.BodyKey).GetString()!,
                    root.GetProperty(MockCaptureWriter.CredentialsValidKey).GetBoolean(),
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

}
