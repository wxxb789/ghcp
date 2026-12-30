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
/// The translated Responses `instructions` value. An escape-free UTF-8 system block is re-emitted
/// as its own bytes; every other block is decoded, joined with one space and JS-escaped, which for
/// escape-free blocks is the same spelling. Both cases must produce one identical token.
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
