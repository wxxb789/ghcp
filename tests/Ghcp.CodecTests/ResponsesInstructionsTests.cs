using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;

namespace Ghcp.CodecTests;

/// <summary>
/// The translated Responses `instructions` value. A system block whose token already carries the
/// JavaScript spelling (raw text, or its escapes exactly as <c>JsJsonWriter</c> writes them) is
/// re-emitted as its own bytes; every other block is decoded, joined with one space and JS-escaped,
/// which must produce the same token.
/// </summary>
public sealed class ResponsesInstructionsTests
{
    private static readonly ModelProfile Profile = new(new CopilotModel
    {
        Id = JsonElement.Parse("\"claude-sonnet-4.5\""),
        SupportedEndpoints = ["/chat/completions", "/v1/messages"],
        Capabilities = new CopilotModelCapabilities
        {
            Supports = new CopilotModelSupports { ReasoningEffort = ["low", "medium", "high"] },
            Limits = new CopilotModelLimits { MaxOutputTokens = JsonElement.Parse("64000") },
        },
    });

    [Test, Timeout(10_000)]
    public async Task EscapeFreeBlocksAreCopiedVerbatim(CancellationToken ct)
    {
        byte[] body = await EncodeAsync(
            """[{"type":"text","text":"alpha"},{"type":"text","text":"beta four"},{"type":"text","text":"café"}]""",
            ct);

        // Escape-free blocks need no escaping, so the token is the source bytes joined by one space
        // (the non-ASCII block stays raw UTF-8, which is what the JS writer emits for it too).
        await Assert.That(InstructionsToken(body).Span.SequenceEqual("\"alpha beta four café\""u8))
            .IsTrue()
            .Because(Encoding.UTF8.GetString(InstructionsToken(body).Span));
        await Assert.That(InstructionsText(body)).IsEqualTo("alpha beta four café");
    }

    [Test, Timeout(10_000)]
    public async Task BlocksWithEscapesTakeTheEscapedSpelling(CancellationToken ct)
    {
        byte[] body = await EncodeAsync(
            """[{"type":"text","text":"quote \" backslash \\ newline \n caf\u00e9"},{"type":"text","text":"tail"}]""",
            ct);

        string expected = "quote \" backslash \\ newline \n café tail";
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsJsonWriter.WriteString(writer, expected);
            writer.Flush();
        }

        await Assert.That(InstructionsToken(body).Span.SequenceEqual(buffer.WrittenSpan))
            .IsTrue()
            .Because(Encoding.UTF8.GetString(InstructionsToken(body).Span));
        await Assert.That(InstructionsText(body)).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task EmptiedSystemPromptWritesNull(CancellationToken ct)
    {
        byte[] body = await EncodeAsync("""[{"type":"text","text":""}]""", ct);

        await Assert.That(InstructionsToken(body).Span.SequenceEqual("null"u8)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyTokenInstructionsWriteNull(CancellationToken ct)
    {
        // The Messages decoder drops empty text blocks, so this shape only arrives from another
        // adapter or a synthesized request: a present, empty borrowed token must still write the
        // joined form's null rather than an empty string.
        using RequestBufferLease lease = await ReadRequestAsync(
            Encoding.UTF8.GetBytes(
                """{"model":"claude-sonnet-4.5","max_tokens":64,"stream":false,"system":[{"type":"text","text":"kept"}],"messages":[{"role":"user","content":"hi"}]}"""),
            ct);
        ConversationRequest request = Decode(lease);

        ConversationJson emptyJson = ConversationJson.FromOwned("\"\""u8.ToArray());
        var reader = new Utf8JsonReader(emptyJson.Span);
        reader.Read();
        ConversationText empty = ConversationText.FromToken(emptyJson, ref reader);
        ConversationRequest emptied = request with { Instructions = [new ConversationPart.TextPart(empty)] };
        byte[] emptiedBody = CopilotResponsesRequestEncoder.Encode(emptied, Profile).Body.ToArray();

        await Assert.That(InstructionsToken(emptiedBody).Span.SequenceEqual("null"u8))
            .IsTrue()
            .Because(Encoding.UTF8.GetString(InstructionsToken(emptiedBody).Span));
    }

    /// <summary>
    /// A real Claude Code prompt is multi-line: its JSON token carries <c>\n</c> every few dozen
    /// characters. Those escapes are already spelled the way the JS escaper would spell them, so the
    /// encode must stay a byte copy instead of transcoding the whole prompt to UTF-16 and back.
    /// </summary>
    [Test, Timeout(60_000)]
    public async Task MultiLineSystemPromptKeepsJsSpellingWithoutTranscoding(CancellationToken ct)
    {
        (string bigText, string tailText) = await MultiLineSystemPromptAsync(ct);
        byte[] request = BuildMultiLineRequest(bigText, tailText);

        using RequestBufferLease lease = await ReadRequestAsync(request, ct);
        ConversationRequest decoded = Decode(lease);
        byte[] encoded = CopilotResponsesRequestEncoder.Encode(decoded, Profile).Body.ToArray();

        string expected = bigText + " " + tailText;
        var oracle = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(oracle))
        {
            JsJsonWriter.WriteString(writer, expected);
            writer.Flush();
        }

        await Assert.That(InstructionsToken(encoded).Span.SequenceEqual(oracle.WrittenSpan))
            .IsTrue()
            .Because("the token must be the JS spelling of the joined prompt");

        int sink = encoded.Length;
        for (int iteration = 0; iteration < 8; iteration++)
        {
            sink += CopilotResponsesRequestEncoder.Encode(decoded, Profile).Body.Length;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 16; iteration++)
        {
            sink += CopilotResponsesRequestEncoder.Encode(decoded, Profile).Body.Length;
        }

        long bytesPerEncode = (GC.GetAllocatedBytesForCurrentThread() - before) / 16;
        await Assert.That(bytesPerEncode).IsLessThanOrEqualTo(300_000)
            .Because($"a multi-line system prompt encode allocated {bytesPerEncode} B");
        await Assert.That(sink).IsGreaterThan(0);
    }

    /// <summary>
    /// Escape spellings the JS escaper never produces (<c>\/</c>, <c>\u0061</c>, uppercase hex, an
    /// escaped surrogate pair, an escaped <c>U+2028</c>) must still come out in the JS spelling.
    /// </summary>
    [Test, Timeout(10_000)]
    public async Task AlternateEscapeSpellingsAreRewrittenInJsSpelling(CancellationToken ct)
    {
        byte[] body = await EncodeAsync(
            """[{"type":"text","text":"slash a\/b unicode \u0061 upper \u001B line \u2028 pair \ud83d\ude00 end"}]""",
            ct);

        string expected = "slash a/b unicode a upper \u001b line \u2028 pair 😀 end";
        var oracle = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(oracle))
        {
            JsJsonWriter.WriteString(writer, expected);
            writer.Flush();
        }

        await Assert.That(InstructionsToken(body).Span.SequenceEqual(oracle.WrittenSpan))
            .IsTrue()
            .Because(Encoding.UTF8.GetString(InstructionsToken(body).Span));
        await Assert.That(InstructionsText(body)).IsEqualTo(expected);
    }

    [Test, Timeout(10_000)]
    public async Task CanonicalEscapesAreCopiedVerbatim(CancellationToken ct)
    {
        byte[] body = await EncodeAsync(
            """[{"type":"text","text":"vertical \u000b nul \u0000 quote \" backslash \\ tab \t"}]""",
            ct);

        await Assert.That(InstructionsToken(body).Span.SequenceEqual(
                "\"vertical \\u000b nul \\u0000 quote \\\" backslash \\\\ tab \\t\""u8))
            .IsTrue()
            .Because(Encoding.UTF8.GetString(InstructionsToken(body).Span));
    }

    private static byte[] BuildMultiLineRequest(string bigText, string tailText)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString("model", "claude-sonnet-4.5");
        writer.WriteNumber("max_tokens", 64);
        writer.WriteBoolean("stream", false);
        writer.WriteStartArray("system");
        foreach (string text in (ReadOnlySpan<string>)[bigText, tailText])
        {
            writer.WriteStartObject();
            writer.WriteString("type", "text");
            writer.WriteString("text", text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("messages");
        writer.WriteStartObject();
        writer.WriteString("role", "user");
        writer.WriteString("content", "hi");
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static async Task<(string BigText, string TailText)> MultiLineSystemPromptAsync(CancellationToken ct)
    {
        string path = Path.Combine(OracleProvenanceTests.FindRepoRoot(), "bench", "scenarios", "s3", "request.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement system = document.RootElement.GetProperty("system");
        string big = system[0].GetProperty("text").GetString()!;
        string tail = system[1].GetProperty("text").GetString()!;

        // Every 80th pair of characters becomes a line break, the shape a real system prompt has.
        var lines = new StringBuilder(big.Length + (big.Length / 40));
        for (int start = 0; start < big.Length; start += 80)
        {
            int end = Math.Min(start + 80, big.Length);
            int keep = Math.Max(start, end - 2);
            lines.Append(big, start, keep - start);
            if (keep < end)
            {
                lines.Append('\n');
            }
        }

        return (lines.ToString(), tail);
    }

    private static async Task<RequestBufferLease> ReadRequestAsync(byte[] body, CancellationToken ct)
    {
        using var stream = new MemoryStream(body);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            return await RequestBufferLease.ReadAsync(pipe, ct);
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    private static ConversationRequest Decode(RequestBufferLease lease)
    {
        AnthropicMessagesValidationResult validation =
            AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json");
        AnthropicMessagesRequestFacts facts = validation.Facts
            ?? throw new InvalidOperationException(validation.Error?.Message ?? "invalid test request");
        return AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, new CopilotRequestContext());
    }

    private static async Task<byte[]> EncodeAsync(string systemJson, CancellationToken ct)
    {
        string request = """
            {"model":"claude-sonnet-4.5","max_tokens":64,"stream":false,"system":SYSTEM,
             "messages":[{"role":"user","content":"hi"}]}
            """.Replace("SYSTEM", systemJson, StringComparison.Ordinal);
        byte[] body = Encoding.UTF8.GetBytes(request);
        using var stream = new MemoryStream(body);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            AnthropicMessagesValidationResult validation =
                AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json");
            await Assert.That(validation.Error).IsNull().Because("the test request is valid");
            AnthropicMessagesRequestFacts facts = validation.Facts!;
            ConversationRequest decoded = AnthropicMessagesRequestDecoder.Decode(
                lease,
                facts,
                facts.Model,
                new CopilotRequestContext());
            return CopilotResponsesRequestEncoder.Encode(decoded, Profile).Body.ToArray();
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    private static string? InstructionsText(byte[] body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("instructions").GetString();
    }

    private static ReadOnlyMemory<byte> InstructionsToken(byte[] body)
    {
        var reader = new Utf8JsonReader(body);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool instructions = reader.ValueTextEquals("instructions"u8);
            reader.Read();
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }

            if (instructions)
            {
                int start = checked((int)reader.TokenStartIndex);
                return body.AsMemory(start, checked((int)reader.BytesConsumed) - start);
            }
        }

        throw new InvalidOperationException("the encoded body has no instructions property");
    }
}
