using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

public sealed class CopilotMessagesFrameWriterTests
{
    public static IEnumerable<string> ResponseCaseNames()
    {
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotMessagesWire"), "response");
        foreach (string path in Directory.GetFiles(directory, "*.meta.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".meta.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(ResponseCaseNames)), Timeout(10_000)]
    public async Task ResponseFixtureMatchesWriter(string caseName, CancellationToken ct)
    {
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotMessagesWire"), "response");
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        string upstreamKind = meta.RootElement.GetProperty("upstreamKind").GetString()!;
        await Assert.That(meta.RootElement.GetProperty("clientStatus").GetInt32()).IsEqualTo(200).Because(caseName);
        if (upstreamKind == "json")
        {
            byte[] upstream = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".upstream.json"), ct);
            byte[] client = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".client.json"), ct);
            await Assert.That(client.SequenceEqual(upstream)).IsTrue().Because(caseName);
            await Assert.That(meta.RootElement.GetProperty("expectedContentType").GetString()).IsEqualTo("application/json");
            string jsonOracle = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.json"), ct);
            JsonElement jsonPatchedOracle = FixtureJson.ApplyDeltaPatches(
                JsonElement.Parse(jsonOracle),
                meta.RootElement.GetProperty("deltas"));
            await Assert.That(FixtureJson.CanonicalEqual(jsonPatchedOracle, JsonElement.Parse(Encoding.UTF8.GetString(client))))
                .IsTrue().Because(caseName);
            bool bytesDiffer = !string.Equals(jsonOracle, Encoding.UTF8.GetString(client), StringComparison.Ordinal);
            bool hasDelta = meta.RootElement.GetProperty("deltas").EnumerateArray()
                .Any(static delta => delta.GetProperty("id").GetString() == "messages-response-bytes");
            await Assert.That(hasDelta).IsEqualTo(bytesDiffer).Because(caseName);
            return;
        }

        string upstreamSse = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".upstream.sse"), ct);
        string expectedClient = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".client.sse"), ct);
        string oracle = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.sse"), ct);
        await Assert.That(upstreamKind).IsEqualTo("sse").Because(caseName);
        await Assert.That(meta.RootElement.GetProperty("expectedContentType").GetString()).IsEqualTo("text/event-stream");

        string actual = ReadAndFormat(Encoding.UTF8.GetBytes(upstreamSse));
        await Assert.That(actual).IsEqualTo(expectedClient)
            .Because($"{caseName}: actual {Describe(actual)} expected {Describe(expectedClient)}");

        JsonElement patchedOracle = FixtureJson.ApplyDeltaPatches(
            FixtureJson.SseToJson(oracle),
            meta.RootElement.GetProperty("deltas"));
        JsonElement expectedJson = FixtureJson.SseToJson(expectedClient);
        await Assert.That(FixtureJson.CanonicalEqual(patchedOracle, expectedJson)).IsTrue()
            .Because($"{caseName}: oracle {patchedOracle} expected {expectedJson}");
    }

    [Test, Timeout(10_000)]
    public async Task FixtureSetIsCompleteAndCoversProtocolEdges(CancellationToken ct)
    {
        List<string> names = ResponseCaseNames().ToList();
        await Assert.That(names.Count).IsGreaterThanOrEqualTo(15);
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotMessagesWire"), "response");
        var allowedDeltas = new HashSet<string>(StringComparer.Ordinal) { "messages-sse-multiline", "messages-response-bytes" };
        int sseCases = 0;
        int jsonCases = 0;
        bool multiline = false;
        bool dataLess = false;
        bool crOnly = false;
        foreach (string name in names)
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, name + ".meta.json"));
            string kind = meta.RootElement.GetProperty("upstreamKind").GetString()!;
            if (kind == "sse")
            {
                sseCases++;
                await Assert.That(File.Exists(Path.Combine(directory, name + ".upstream.sse"))).IsTrue();
                await Assert.That(File.Exists(Path.Combine(directory, name + ".oracle.sse"))).IsTrue();
                await Assert.That(File.Exists(Path.Combine(directory, name + ".client.sse"))).IsTrue();
                multiline |= name == "multiline";
                dataLess |= name == "dataless-retry";
                crOnly |= name == "cr-only";
            }
            else
            {
                jsonCases++;
                await Assert.That(File.Exists(Path.Combine(directory, name + ".upstream.json"))).IsTrue();
                await Assert.That(File.Exists(Path.Combine(directory, name + ".oracle.json"))).IsTrue();
                await Assert.That(File.Exists(Path.Combine(directory, name + ".client.json"))).IsTrue();
            }

            foreach (JsonElement delta in meta.RootElement.GetProperty("deltas").EnumerateArray())
            {
                await Assert.That(allowedDeltas.Contains(delta.GetProperty("id").GetString()!)).IsTrue().Because(name);
            }
        }

        await Assert.That(sseCases).IsGreaterThanOrEqualTo(10);
        await Assert.That(jsonCases).IsGreaterThanOrEqualTo(3);
        await Assert.That(multiline).IsTrue();
        await Assert.That(dataLess).IsTrue();
        await Assert.That(crOnly).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatFrameSplitsTrailingNewlineIntoEmptyDataLine(CancellationToken ct)
    {
        byte[] formatted = CopilotMessagesFrameWriter.FormatFrame(null, "a\n"u8.ToArray());
        await Assert.That(Encoding.UTF8.GetString(formatted)).IsEqualTo("data: a\ndata: \n\n");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatFrameEncodesUnicodeEventName(CancellationToken ct)
    {
        byte[] formatted = CopilotMessagesFrameWriter.FormatFrame("héllo", "x"u8.ToArray());
        await Assert.That(Encoding.UTF8.GetString(formatted)).IsEqualTo("event: héllo\ndata: x\n\n");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FormatFrameDoesNotSplitCarriageReturn(CancellationToken ct)
    {
        byte[] formatted = CopilotMessagesFrameWriter.FormatFrame(null, "a\rb"u8.ToArray());
        await Assert.That(formatted.SequenceEqual("data: a\rb\n\n"u8.ToArray())).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PipeWriterMatchesFormatFrameForEachResponseFixture(CancellationToken ct)
    {
        int cases = 0;
        string directory = Path.Combine(FixtureJson.FixtureDirectory("CopilotMessagesWire"), "response");
        foreach (string caseName in ResponseCaseNames())
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            if (meta.RootElement.GetProperty("upstreamKind").GetString() != "sse")
            {
                continue;
            }

            string upstreamSse = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".upstream.sse"), ct);
            string expectedClient = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".client.sse"), ct);
            await Assert.That(ReadAndFormatViaPipe(Encoding.UTF8.GetBytes(upstreamSse))).IsEqualTo(expectedClient).Because(caseName);
            cases++;
        }

        await Assert.That(cases).IsGreaterThanOrEqualTo(10);
    }

    private static string ReadAndFormat(ReadOnlySpan<byte> bytes)
    {
        byte[] copy = bytes.ToArray();
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(copy));
        var output = new StringBuilder();
        using var parser = new SseFrameReader(SseFieldRule.FetchEventStream);
        while (parser.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            output.Append(Encoding.UTF8.GetString(CopilotMessagesFrameWriter.FormatFrame(frame.Event, frame.Data.ToArray())));
        }

        return output.ToString();
    }

    private static string ReadAndFormatViaPipe(byte[] bytes)
    {
        var input = new Pipe();
        bytes.AsSpan().CopyTo(input.Writer.GetSpan(bytes.Length));
        input.Writer.Advance(bytes.Length);
        input.Writer.Complete();
        var output = new Pipe();
        using var parser = new SseFrameReader(SseFieldRule.FetchEventStream);
        while (true)
        {
            ReadResult result = input.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
            SequenceReader<byte> reader = new(result.Buffer);
            while (parser.TryRead(ref reader, out SseFrame frame, isFinalBlock: result.IsCompleted))
            {
                CopilotMessagesFrameWriter.WriteFrame(output.Writer, frame.Event, frame.Data.ToArray());
            }

            input.Reader.AdvanceTo(reader.Position);
            if (result.IsCompleted)
            {
                break;
            }
        }

        input.Reader.Complete();
        output.Writer.Complete();
        ReadResult outputResult = output.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
        byte[] outputBytes = outputResult.Buffer.ToArray();
        output.Reader.AdvanceTo(outputResult.Buffer.End);
        output.Reader.Complete();
        return Encoding.UTF8.GetString(outputBytes);
    }

    private static string Describe(string text) => FixtureJson.DescribeSse(text);
}
