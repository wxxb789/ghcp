using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class CopilotResponsesFrameTests
{
    private static readonly HashSet<string> AllowedDeltas =
    [
        "responses-sse-multiline",
        "responses-response-bytes",
        "runtime-error-message",
    ];

    public static IEnumerable<string> ResponseCaseNames()
    {
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotResponsesWire"), "response");
        foreach (string path in Directory.GetFiles(directory, "*.meta.json").Order(StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".meta.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(ResponseCaseNames)), Timeout(10_000)]
    public async Task ResponseFixtureMatchesProduct(string caseName, CancellationToken ct)
    {
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotResponsesWire"), "response");
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        JsonElement metaRoot = meta.RootElement;
        bool requestStream = metaRoot.GetProperty("requestStream").GetBoolean();
        string upstreamKind = metaRoot.GetProperty("upstreamKind").GetString()!;
        string oracleKind = metaRoot.GetProperty("oracleKind").GetString()!;
        string clientKind = metaRoot.GetProperty("clientKind").GetString()!;
        string upstreamText = await File.ReadAllTextAsync(
            Path.Combine(directory, caseName + ".upstream." + upstreamKind),
            ct);
        string oracleText = await File.ReadAllTextAsync(
            Path.Combine(directory, caseName + ".oracle." + oracleKind),
            ct);
        string clientText = await File.ReadAllTextAsync(
            Path.Combine(directory, caseName + ".client." + clientKind),
            ct);
        JsonElement deltas = metaRoot.GetProperty("deltas");
        bool runtimeMessage = deltas.EnumerateArray()
            .Any(static delta => delta.GetProperty("id").GetString() == "runtime-error-message");

        if (runtimeMessage)
        {
            using JsonDocument oracleDoc = JsonDocument.Parse(oracleText);
            using JsonDocument clientDoc = JsonDocument.Parse(clientText);
            await Assert.That(FixtureJson.CanonicalEqual(
                BlankErrorMessage(oracleDoc.RootElement),
                BlankErrorMessage(clientDoc.RootElement))).IsTrue().Because(caseName);
            await Assert.That(clientDoc.RootElement.GetProperty("error").GetProperty("message").GetString())
                .IsEqualTo(string.Empty).Because(caseName);
        }
        else if (oracleKind == "sse")
        {
            JsonElement patchedOracle = FixtureJson.ApplyDeltaPatches(
                FixtureJson.SseToJson(oracleText),
                deltas);
            await Assert.That(FixtureJson.CanonicalEqual(patchedOracle, FixtureJson.SseToJson(clientText)))
                .IsTrue().Because(caseName);
        }
        else
        {
            JsonElement patchedOracle = FixtureJson.ApplyDeltaPatches(
                JsonElement.Parse(oracleText),
                deltas);
            await Assert.That(FixtureJson.CanonicalEqual(patchedOracle, JsonElement.Parse(clientText)))
                .IsTrue().Because(caseName);
        }

        if (requestStream)
        {
            byte[] upstreamBytes = Encoding.UTF8.GetBytes(upstreamText);
            (string actual, PatchTerminal terminal) = RunStream(upstreamBytes, upstreamKind == "sse");
            if (metaRoot.GetProperty("canonicalEventsOnly").GetBoolean())
            {
                await Assert.That(FixtureJson.CanonicalEqual(FixtureJson.SseToJson(actual), FixtureJson.SseToJson(clientText)))
                    .IsTrue().Because($"{caseName}: actual {FixtureJson.DescribeSse(actual)} expected {FixtureJson.DescribeSse(clientText)}");
            }
            else
            {
                await Assert.That(actual).IsEqualTo(clientText)
                    .Because($"{caseName}: actual {FixtureJson.DescribeSse(actual)} expected {FixtureJson.DescribeSse(clientText)}");
            }

            await Assert.That(TerminalName(terminal))
                .IsEqualTo(metaRoot.GetProperty("expectedTerminal").GetString())
                .Because(caseName);
        }
        else if (metaRoot.GetProperty("clientStatus").GetInt32() == 200)
        {
            await Assert.That(clientText).IsEqualTo(upstreamText).Because(caseName);
            JsonRewriteParseResult parsed = JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(upstreamText), rejectDuplicateKeys: false);
            await Assert.That(parsed.Success).IsTrue().Because(caseName);
            await Assert.That(TerminalName(ResponsesTerminalObserver.ObserveNonStream(parsed.Root)))
                .IsEqualTo(metaRoot.GetProperty("expectedTerminal").GetString()).Because(caseName);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FixtureSetIsCompleteAndCoversProtocolEdges(CancellationToken ct)
    {
        List<string> names = ResponseCaseNames().ToList();
        await Assert.That(names.Count).IsGreaterThanOrEqualTo(35);
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotResponsesWire"), "response");
        foreach (string name in names)
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, name + ".meta.json"));
            foreach (JsonElement delta in meta.RootElement.GetProperty("deltas").EnumerateArray())
            {
                await Assert.That(AllowedDeltas.Contains(delta.GetProperty("id").GetString()!)).IsTrue().Because(name);
            }
        }

        foreach (string required in new[]
        {
            "framing-id",
            "framing-id-empty",
            "framing-id-bare",
            "framing-id-zero",
            "framing-id-nul",
            "framing-no-carry-over",
            "framing-retry-comment",
            "framing-multiline",
            "framing-done",
            "framing-nonjson",
            "framing-number",
            "framing-unterminated",
            "framing-crlf",
            "framing-cr-only",
            "identity-response-drift",
            "identity-presseed-delta-untouched",
            "identity-no-event-does-not-seed",
            "identity-done-seed-drift",
            "identity-readded-item",
            "identity-empty-seed",
            "identity-seed-and-item-id-same-frame",
            "identity-sequence-number",
            "identity-unmutated-raw-bytes",
            "terminal-completed",
            "terminal-incomplete",
            "terminal-failed-status",
            "terminal-completed-with-error",
            "terminal-failed-event-no-error",
            "stream-eof-no-terminal",
            "nonstream-json",
            "nonstream-201",
            "nonstream-failed-status",
            "nonstream-nonjson",
            "nonstream-sse-body",
            "stream-json-body",
        })
        {
            await Assert.That(names.Contains(required)).IsTrue().Because(required);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatFrameKeepsEmptyIdAndNulBytes(CancellationToken ct)
    {
        byte[] empty = CopilotResponsesFrameWriter.FormatFrame("message", string.Empty, "x"u8.ToArray());
        await Assert.That(Encoding.UTF8.GetString(empty)).IsEqualTo("id: \nevent: message\ndata: x\n\n");
        byte[] nul = CopilotResponsesFrameWriter.FormatFrame(null, "a\0b", "x"u8.ToArray());
        await Assert.That(nul.SequenceEqual("id: a\0b\ndata: x\n\n"u8.ToArray())).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatFrameSplitsMultilineAndTrailingNewline(CancellationToken ct)
    {
        byte[] formatted = CopilotResponsesFrameWriter.FormatFrame(null, null, "a\n"u8.ToArray());
        await Assert.That(Encoding.UTF8.GetString(formatted)).IsEqualTo("data: a\ndata: \n\n");
        byte[] multi = CopilotResponsesFrameWriter.FormatFrame("e", "1", "a\nb"u8.ToArray());
        await Assert.That(Encoding.UTF8.GetString(multi)).IsEqualTo("id: 1\nevent: e\ndata: a\ndata: b\n\n");
        byte[] empty = CopilotResponsesFrameWriter.FormatFrame(null, null, ReadOnlyMemory<byte>.Empty);
        await Assert.That(Encoding.UTF8.GetString(empty)).IsEqualTo("data: \n\n");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatFrameOmitsFalsyEventAndKeepsCarriageReturn(CancellationToken ct)
    {
        byte[] noEvent = CopilotResponsesFrameWriter.FormatFrame(string.Empty, null, "x"u8.ToArray());
        await Assert.That(Encoding.UTF8.GetString(noEvent)).IsEqualTo("data: x\n\n");
        byte[] cr = CopilotResponsesFrameWriter.FormatFrame(null, null, "a\rb"u8.ToArray());
        await Assert.That(cr.SequenceEqual("data: a\rb\n\n"u8.ToArray())).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task WriteFrameMatchesFormatFrameForSseFixtures(CancellationToken ct)
    {
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotResponsesWire"), "response");
        int cases = 0;
        foreach (string caseName in ResponseCaseNames())
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            if (meta.RootElement.GetProperty("upstreamKind").GetString() != "sse"
                || !meta.RootElement.GetProperty("requestStream").GetBoolean())
            {
                continue;
            }

            byte[] upstream = await File.ReadAllBytesAsync(
                Path.Combine(directory, caseName + ".upstream.sse"),
                ct);
            string expected = await File.ReadAllTextAsync(
                Path.Combine(directory, caseName + ".client." + meta.RootElement.GetProperty("clientKind").GetString()),
                ct);
            string actual = RunRawFramer(upstream);
            if (!meta.RootElement.GetProperty("canonicalEventsOnly").GetBoolean())
            {
                await Assert.That(actual).IsEqualTo(expected)
                    .Because($"{caseName}: {FixtureJson.DescribeSse(actual)} vs {FixtureJson.DescribeSse(expected)}");
            }

            cases++;
        }

        await Assert.That(cases).IsGreaterThanOrEqualTo(20);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ProductionPipelineReplacesInvalidUtf8AndStabilizesId(CancellationToken ct)
    {
        byte[] upstream = [
            .. "event: response.created\ndata: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_"u8,
            0xFF,
            .. "\"}}\n\n"u8,
            .. "event: response.completed\ndata: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_B\",\"status\":\"completed\"}}\n\n"u8,
            .. "data: {\"type\":\"response.output_text.delta\",\"delta\":\"a"u8,
            0xFF,
            .. "b\"}\n\n"u8,
        ];
        (string text, PatchTerminal terminal) = RunStream(upstream, sseInput: true);
        await Assert.That(terminal).IsEqualTo(PatchTerminal.None);
        await Assert.That(text.Contains('\uFFFD')).IsTrue();
        await Assert.That(text.Contains("resp_B", StringComparison.Ordinal)).IsFalse();
        string[] dataLines = text.Split('\n')
            .Where(static line => line.StartsWith("data: ", StringComparison.Ordinal))
            .Select(static line => line["data: ".Length..])
            .ToArray();
        await Assert.That(dataLines.Length).IsEqualTo(3);
        for (int index = 0; index < 2; index++)
        {
            using JsonDocument frame = JsonDocument.Parse(dataLines[index]);
            await Assert.That(frame.RootElement.GetProperty("response").GetProperty("id").GetString())
                .IsEqualTo("resp_\uFFFD")
                .Because(dataLines[index]);
        }

        using JsonDocument deltaFrame = JsonDocument.Parse(dataLines[2]);
        await Assert.That(deltaFrame.RootElement.GetProperty("delta").GetString()).IsEqualTo("a\uFFFDb");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ProductionPipelineWritesMultilineSpanEditsAndObservesTerminalError(CancellationToken ct)
    {
        byte[] upstream = Encoding.UTF8.GetBytes(
            "event: response.created\n"
            + "data: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_A\"}}\n\n"
            + "data: {\"type\":\"response.output_text.delta\",\"t\\u0079pe\":\"response.failed\",\n"
            + "data: \"response\":{\"id\":\"superseded\",\"status\":\"completed\",\"error\":false\n"
            + "data: },\"resp\\u006fnse\":{\"id\":\"resp_B\",\"status\":\"completed\","
            + "\"error\":false,\"err\\u006fr\":[{\"detail\":\"older\",\"detail\":\"bad\"}]}}\n\n");
        (string text, PatchTerminal terminal) = RunStream(upstream, sseInput: true);
        await Assert.That(terminal).IsEqualTo(PatchTerminal.ResponseFailed);
        const string ExpectedSecond =
            "data: {\"t\\u0079pe\":\"response.failed\",\n"
            + "data: \"resp\\u006fnse\":{\"id\":\"resp_A\",\"status\":\"completed\",\"err\\u006fr\":[{\"detail\":\"bad\"}]}}\n\n";
        await Assert.That(text.EndsWith(ExpectedSecond, StringComparison.Ordinal)).IsTrue().Because(text);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static string RunRawFramer(byte[] upstream)
    {
        var output = new Pipe();
        var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(upstream));
        using var reader = new SseFrameReader(SseFieldRule.FetchEventStream);
        while (reader.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
        {
            CopilotResponsesFrameWriter.WriteFrame(output.Writer, frame.Event, frame.Id, frame.Data.ToArray());
        }

        output.Writer.Complete();
        ReadResult result = output.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
        byte[] bytes = result.Buffer.ToArray();
        output.Reader.AdvanceTo(result.Buffer.End);
        output.Reader.Complete();
        return Encoding.UTF8.GetString(bytes);
    }

    private static (string Text, PatchTerminal Terminal) RunStream(byte[] upstreamBytes, bool sseInput)
    {
        var output = new Pipe();
        var pipeline = new ResponsesStreamFramePipeline();
        if (sseInput)
        {
            var input = new SequenceReader<byte>(new ReadOnlySequence<byte>(upstreamBytes));
            using var reader = new SseFrameReader(SseFieldRule.FetchEventStream);
            while (reader.TryRead(ref input, out SseFrame frame, isFinalBlock: true))
            {
                pipeline.WriteFrame(output.Writer, in frame);
            }
        }

        output.Writer.Complete();
        ReadResult result = output.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
        byte[] bytes = result.Buffer.ToArray();
        output.Reader.AdvanceTo(result.Buffer.End);
        output.Reader.Complete();
        return (Encoding.UTF8.GetString(bytes), pipeline.Complete(clientAborted: false));
    }

    private static string TerminalName(PatchTerminal terminal) =>
        terminal switch
        {
            PatchTerminal.None => "none",
            PatchTerminal.ResponseFailed => "response_failed",
            PatchTerminal.ResponseStreamEof => "response_stream_eof",
            _ => "unknown",
        };

    private static JsonElement BlankErrorMessage(JsonElement root)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(root.GetRawText())!;
        if (node["error"] is System.Text.Json.Nodes.JsonObject error)
        {
            error["message"] = string.Empty;
        }

        using JsonDocument document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }
}
