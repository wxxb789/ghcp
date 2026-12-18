using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotChatWire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class CopilotChatFrameProjectionTests
{
    private static readonly HashSet<string> AllowedDeltaIds =
    [
        "chat-token-field",
        "legacy-upgrade",
        "chat-validation-current-fields",
        "chat-duplicate-keys",
        "chat-invalid-utf8",
        "chat-content-type",
        "chat-response-no-choices",
    ];

    public static IEnumerable<string> ResponseCaseNames()
    {
        string directory = FixtureJson.FixtureDirectory("CopilotChatWire", "response");
        foreach (string path in Directory.GetFiles(directory, "*.meta.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".meta.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(ResponseCaseNames)), Timeout(10_000)]
    public async Task ResponseFixtureMatchesOracle(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotChatWire", "response");
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        JsonElement root = meta.RootElement;
        bool requestStream = root.GetProperty("requestStream").GetBoolean();
        string upstreamKind = root.GetProperty("upstreamKind").GetString()!;
        string oracleFormat = root.GetProperty("oracleFormat").GetString()!;
        string clientFormat = root.GetProperty("clientFormat").GetString()!;
        int expectedStatus = root.GetProperty("clientStatus").GetInt32();
        string expectedContentType = root.GetProperty("expectedContentType").GetString()!;

        byte[] upstreamBytes = await File.ReadAllBytesAsync(Path.Combine(directory, $"{caseName}.upstream.{upstreamKind}"), ct);
        if (caseName == "stream-crlf")
        {
            await Assert.That(upstreamBytes.AsSpan().IndexOf("\r\n\r\n"u8) >= 0).IsTrue();
        }

        DefaultHttpContext context = CreateContext();
        HttpResponse response = context.Response;
        if (requestStream)
        {
            await using var upstream = new MemoryStream(upstreamBytes);
            await CopilotChatResponseShaper.WriteStreamAsync(response, upstream, ct);
        }
        else
        {
            await CopilotChatResponseShaper.WriteNonStreamAsync(response, upstreamBytes, ct);
        }

        byte[] actualBytes = ((MemoryStream)response.Body).ToArray();
        string actual = Encoding.UTF8.GetString(actualBytes);
        string clientPath = Path.Combine(directory, $"{caseName}.client.{clientFormat}");
        string expectedClient = await File.ReadAllTextAsync(clientPath, ct);

        await Assert.That(response.StatusCode).IsEqualTo(expectedStatus).Because($"{caseName} status");
        await Assert.That(response.ContentType ?? string.Empty).IsEqualTo(expectedContentType).Because($"{caseName} content type");
        if (requestStream)
        {
            await Assert.That(response.Headers.CacheControl.ToString()).IsEqualTo("no-cache").Because($"{caseName} cache-control");
        }

        if (clientFormat == "json")
        {
            await Assert.That(FixtureJson.CanonicalEqual(actual, expectedClient))
                .IsTrue()
                .Because($"{caseName}: actual {actual} expected {expectedClient}");
        }
        else
        {
            await Assert.That(FixtureJson.SseEqual(actual, expectedClient))
                .IsTrue()
                .Because($"{caseName}: actual {FixtureJson.DescribeSse(actual)} expected {FixtureJson.DescribeSse(expectedClient)}");
        }

        string oracleText = await File.ReadAllTextAsync(Path.Combine(directory, $"{caseName}.oracle.{oracleFormat}"), ct);
        JsonElement oracleValue = oracleFormat == "json"
            ? JsonElement.Parse(oracleText)
            : FixtureJson.SseToJson(oracleText);
        JsonElement expectedValue = clientFormat == "json"
            ? JsonElement.Parse(expectedClient)
            : FixtureJson.SseToJson(expectedClient);
        foreach (JsonElement delta in root.GetProperty("deltas").EnumerateArray())
        {
            string id = delta.GetProperty("id").GetString()!;
            await Assert.That(AllowedDeltaIds.Contains(id)).IsTrue();
        }

        JsonElement patched = FixtureJson.ApplyDeltaPatches(oracleValue, root.GetProperty("deltas"));
        await Assert.That(FixtureJson.CanonicalEqual(patched, expectedValue))
            .IsTrue()
            .Because($"{caseName}: oracle patched {FixtureJson.CanonicalText(patched)} expected {FixtureJson.CanonicalText(expectedValue)}");
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamNoOpProjectionKeepsTheInputBytes(CancellationToken ct)
    {
        byte[] input = Encoding.UTF8.GetBytes("""{ "id" : "x", "object" : "chat.completion", "choices" : [ { "index" : 0, "finish_reason" : null, "logprobs" : null, "message" : { "role" : "assistant", "content" : "ok" } } ] }""");
        DefaultHttpContext context = CreateContext();

        bool ok = await CopilotChatResponseShaper.WriteNonStreamAsync(context.Response, input, ct);

        await Assert.That(ok).IsTrue();
        await Assert.That(((MemoryStream)context.Response.Body).ToArray().AsSpan().SequenceEqual(input)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamDropsFalsyToolCallsAndKeepsAnEmptyArray(CancellationToken ct)
    {
        foreach (string literal in new[] { "null", "false", "0", "\"\"" })
        {
            byte[] input = Encoding.UTF8.GetBytes($"{{\"id\":\"x\",\"choices\":[{{\"index\":0,\"message\":{{\"role\":\"assistant\",\"content\":null,\"tool_calls\":{literal}}}}}]}}");
            DefaultHttpContext context = CreateContext();
            await CopilotChatResponseShaper.WriteNonStreamAsync(context.Response, input, ct);
            string output = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
            await Assert.That(output.Contains("\"tool_calls\"", StringComparison.Ordinal)).IsFalse().Because(literal);
        }

        byte[] empty = Encoding.UTF8.GetBytes("""{"id":"x","choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[]}}]}""");
        DefaultHttpContext emptyContext = CreateContext();
        await CopilotChatResponseShaper.WriteNonStreamAsync(emptyContext.Response, empty, ct);
        string emptyOutput = Encoding.UTF8.GetString(((MemoryStream)emptyContext.Response.Body).ToArray());
        await Assert.That(emptyOutput.Contains("\"tool_calls\":[]", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamInvalidBodiesGiveTheReasonedError(CancellationToken ct)
    {
        (string Name, byte[] Body, string ReasonPart)[] cases =
        [
            ("not-json", "not json"u8.ToArray(), "not valid JSON"),
            ("no-choices", "{\"id\":\"x\"}"u8.ToArray(), "no choices"),
            ("choices-null", "{\"choices\":null}"u8.ToArray(), "not an array"),
            ("choices-object", "{\"choices\":{}}"u8.ToArray(), "not an array"),
            ("choice-primitive", "{\"choices\":[1]}"u8.ToArray(), "not an object"),
            ("message-missing", "{\"choices\":[{}]}"u8.ToArray(), "has no message"),
            ("message-null", "{\"choices\":[{\"message\":null}]}"u8.ToArray(), "has no message"),
        ];
        foreach ((string name, byte[] body, string reasonPart) in cases)
        {
            DefaultHttpContext context = CreateContext();
            bool ok = await CopilotChatResponseShaper.WriteNonStreamAsync(context.Response, body, ct);
            string payload = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement error = document.RootElement.GetProperty("error");
            await Assert.That(ok).IsFalse().Because(name);
            await Assert.That(context.Response.StatusCode).IsEqualTo(500).Because(name);
            await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("error").Because(name);
            await Assert.That(error.GetProperty("message").GetString()!.Contains(reasonPart, StringComparison.Ordinal)).IsTrue().Because(name + ": " + payload);
        }
    }

    [Test, Timeout(10_000)]
    public async Task StreamJsonBodyProducesAnEmptyEventStream(CancellationToken ct)
    {
        DefaultHttpContext context = CreateContext();
        await using var upstream = new MemoryStream("""{"id":"x","choices":[]}"""u8.ToArray());

        bool unprojectable = await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

        await Assert.That(unprojectable).IsFalse();
        await Assert.That(context.Response.StatusCode).IsEqualTo(200);
        await Assert.That(context.Response.ContentType).IsEqualTo("text/event-stream");
        await Assert.That(((MemoryStream)context.Response.Body).Length).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task StreamNoOpFrameKeepsRawDataBytes(CancellationToken ct)
    {
        const string frame = "data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\n";
        DefaultHttpContext context = CreateContext();
        await using var upstream = new MemoryStream(Encoding.UTF8.GetBytes(frame));

        await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

        await Assert.That(Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray())).IsEqualTo(frame);
    }

    [Test, Timeout(10_000)]
    public async Task StreamUsesSpecFieldRuleForChat(CancellationToken ct)
    {
        const string firstFrame = "data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\n";
        const string input = firstFrame + "data:\u00A0[DONE]\n\n";
        DefaultHttpContext context = CreateContext();
        await using var upstream = new MemoryStream(Encoding.UTF8.GetBytes(input));

        bool unprojectable = await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

        await Assert.That(unprojectable).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray())).IsEqualTo(firstFrame);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamKeepsMetadataDropsCommentsAndEmptyData(CancellationToken ct)
    {
        const string input = "id: 7\nevent: message\n: comment\nretry: 5\ndata: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\ndata:\n\ndata: [DONE]\n\n";
        DefaultHttpContext context = CreateContext();
        await using var upstream = new MemoryStream(Encoding.UTF8.GetBytes(input));

        await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

        string actual = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        const string expected = "id: 7\nevent: message\ndata: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\ndata: [DONE]\n\n";
        await Assert.That(actual).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task StreamMultiDataEventIsJoinedAndReEmittedOnce(CancellationToken ct)
    {
        const string input = "data: {\"id\":\"x\",\ndata: \"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\n";
        DefaultHttpContext context = CreateContext();
        await using var upstream = new MemoryStream(Encoding.UTF8.GetBytes(input));

        await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

        string actual = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(actual).IsEqualTo("data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"a\"},\"finish_reason\":null,\"logprobs\":null}]}\n\n");
    }

    [Test, Timeout(10_000)]
    public async Task MultilineProjectionKeepsEscapesAndEmitsOneDataLine(CancellationToken ct)
    {
        const string input = "data: {\"choices\":[{\"delta\":{\"role\":\"developer\",\"content\":\"a\\ud800\",\"tool_calls\":[\ndata: {\"function\":{\"arguments\":\"a\\udc00\"}}]},\"extra\":1}]}\n\ndata: [DONE]\n\n";
        DefaultHttpContext context = CreateContext();
        await using var upstream = new MemoryStream(Encoding.UTF8.GetBytes(input));

        await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

        const string expected = "data: {\"choices\":[{\"delta\":{\"content\":\"a\\ud800\",\"tool_calls\":[{\"function\":{\"arguments\":\"a\\udc00\"}}]}}]}\n\ndata: [DONE]\n\n";
        await Assert.That(Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray())).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task StreamUnprojectableFrameStopsWithoutDone(CancellationToken ct)
    {
        const string first = "data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"},\"finish_reason\":null,\"logprobs\":null}]}\n\n";
        string[] badFrames =
        [
            "data: not-json\n\n",
            "data: {\"id\":\"y\"}\n\n",
            "data: {\"id\":\"y\",\"choices\":[{\"delta\":null}]}\n\n",
            "data: {\"id\":\"y\",\"choices\":[{\"delta\":{}}],}\n\n",
        ];
        foreach (string bad in badFrames)
        {
            DefaultHttpContext context = CreateContext();
            string input = first + bad + "data: {\"id\":\"z\",\"choices\":[{\"delta\":{\"content\":\"after\"}}]}\n\ndata: [DONE]\n\n";
            await using var upstream = new MemoryStream(Encoding.UTF8.GetBytes(input));

            bool unprojectable = await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);
            string actual = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

            await Assert.That(unprojectable).IsTrue().Because(bad);
            await Assert.That(actual).IsEqualTo(first).Because(bad);
        }
    }

    [Test, Timeout(10_000)]
    public async Task StreamDeltaPrimitiveProjectsToEmptyObjectAndContinues(CancellationToken ct)
    {
        const string input = "data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":5,\"finish_reason\":null,\"logprobs\":null}]}\n\ndata: [DONE]\n\n";
        DefaultHttpContext context = CreateContext();
        await using var upstream = new MemoryStream(Encoding.UTF8.GetBytes(input));

        await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

        string actual = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(actual).IsEqualTo("data: {\"id\":\"x\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":null,\"logprobs\":null}]}\n\ndata: [DONE]\n\n");
    }

    [Test, Timeout(10_000)]
    public async Task StreamDropsOnlyFalsyAndDeveloperRoles(CancellationToken ct)
    {
        (string Literal, bool Kept)[] cases =
        [
            ("\"developer\"", false),
            ("\"\"", false),
            ("null", false),
            ("false", false),
            ("0", false),
            ("\"assistant\"", true),
            ("\"user\"", true),
            ("[]", true),
        ];
        foreach ((string literal, bool kept) in cases)
        {
            byte[] input = Encoding.UTF8.GetBytes($"data: {{\"choices\":[{{\"delta\":{{\"role\":{literal},\"content\":\"a\"}}}}]}}\n\n");
            DefaultHttpContext context = CreateContext();
            await using var upstream = new MemoryStream(input);

            await CopilotChatResponseShaper.WriteStreamAsync(context.Response, upstream, ct);

            string actual = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
            await Assert.That(actual.Contains("\"role\"", StringComparison.Ordinal)).IsEqualTo(kept).Because(literal);
        }
    }

    private static DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        return context;
    }
}
