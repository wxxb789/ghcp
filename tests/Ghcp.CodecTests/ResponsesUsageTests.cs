using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

/// <summary>The Responses usage splits into the Anthropic usage object (`responses-to-anthropic.ts:200-219`).</summary>
public sealed class ResponsesUsageTests
{
    private static string ClientMessageJson(string usageJson)
    {
        string upstream = usageJson.Length == 0
            ? """{"id":"resp_usage","object":"response","status":"completed","output":[]}"""
            : $$"""{"id":"resp_usage","object":"response","status":"completed","output":[],"usage":{{usageJson}}}""";
        ConversationResponse decoded = CopilotResponsesResponseDecoder.Decode(Encoding.UTF8.GetBytes(upstream), []);
        var output = new ArrayBufferWriter<byte>();
        AnthropicMessagesResponseEncoder.Write(output, decoded);
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    private static JsonElement Usage(string clientJson)
    {
        using JsonDocument document = JsonDocument.Parse(clientJson);
        return document.RootElement.GetProperty("usage").Clone();
    }

    [Test, Timeout(10_000)]
    public async Task CachedInputSplitsFromInputTokens(CancellationToken ct)
    {
        JsonElement usage = Usage(ClientMessageJson(
            """{"input_tokens":100,"output_tokens":5,"input_tokens_details":{"cached_tokens":40}}"""));
        await Assert.That(usage.GetProperty("input_tokens").GetDouble()).IsEqualTo(60d);
        await Assert.That(usage.GetProperty("output_tokens").GetDouble()).IsEqualTo(5d);
        await Assert.That(usage.GetProperty("cache_read_input_tokens").GetDouble()).IsEqualTo(40d);
        await Assert.That(usage.TryGetProperty("cache_creation_input_tokens", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MissingCacheDetailsOmitsCacheRead(CancellationToken ct)
    {
        JsonElement usage = Usage(ClientMessageJson("""{"input_tokens":7,"output_tokens":8}"""));
        await Assert.That(usage.GetProperty("input_tokens").GetDouble()).IsEqualTo(7d);
        await Assert.That(usage.GetProperty("output_tokens").GetDouble()).IsEqualTo(8d);
        await Assert.That(usage.TryGetProperty("cache_read_input_tokens", out _)).IsFalse();
        await Assert.That(usage.TryGetProperty("cache_creation_input_tokens", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ZeroCacheWriteIsOmittedAndPositiveIsCarried(CancellationToken ct)
    {
        JsonElement zero = Usage(ClientMessageJson(
            """{"input_tokens":10,"output_tokens":2,"input_tokens_details":{"cache_write_tokens":0}}"""));
        await Assert.That(zero.TryGetProperty("cache_creation_input_tokens", out _)).IsFalse();

        JsonElement written = Usage(ClientMessageJson(
            """{"input_tokens":10,"output_tokens":2,"input_tokens_details":{"cache_write_tokens":12}}"""));
        await Assert.That(written.GetProperty("cache_creation_input_tokens").GetDouble()).IsEqualTo(12d);
    }

    [Test, Timeout(10_000)]
    public async Task AbsentUsageReportsZeros(CancellationToken ct)
    {
        JsonElement usage = Usage(ClientMessageJson(string.Empty));
        await Assert.That(usage.GetProperty("input_tokens").GetDouble()).IsEqualTo(0d);
        await Assert.That(usage.GetProperty("output_tokens").GetDouble()).IsEqualTo(0d);
        await Assert.That(usage.TryGetProperty("cache_read_input_tokens", out _)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamingStartUsageIsProvisionalAndReasoningTokensStayBehind(CancellationToken ct)
    {
        string wire = string.Join(
            "\n",
            [
                "event: response.created",
                """data: {"type":"response.created","response":{"sequence_number":0,"id":"resp_usage","model":"gpt-4.1","status":"in_progress","output":[],"usage":{"input_tokens":9,"output_tokens":4}}}""",
                string.Empty,
                "event: response.completed",
                """data: {"type":"response.completed","response":{"sequence_number":1,"id":"resp_usage","model":"gpt-4.1","status":"completed","output":[],"usage":{"input_tokens":9,"output_tokens":4,"output_tokens_details":{"reasoning_tokens":3}}}}""",
                string.Empty,
                string.Empty,
            ]);

        var output = new ArrayBufferWriter<byte>();
        using (var encoder = new AnthropicMessagesStreamEncoder(output))
        using (var frames = new SseFrameReader(SseFieldRule.FetchEventStream))
        {
            var decoder = new CopilotResponsesSseDecoder();
            var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(wire)));
            Action<ConversationStreamEvent> emit = encoder.Write;
            while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
            {
                decoder.DecodeFrame(frame.Event, frame.Data, emit);
            }

            decoder.Complete(emit);
        }

        string client = Encoding.UTF8.GetString(output.WrittenSpan);
        List<(string Event, string Data)> events = MessagesToResponsesFixture.Events(output.WrittenMemory);
        int startIndex = events.FindIndex(static item => item.Event == "message_start");
        int deltaIndex = events.FindIndex(static item => item.Event == "message_delta");
        await Assert.That(startIndex).IsGreaterThanOrEqualTo(0).Because(client);
        await Assert.That(deltaIndex).IsGreaterThan(startIndex).Because(client);

        using (JsonDocument startDocument = JsonDocument.Parse(events[startIndex].Data))
        {
            JsonElement usage = startDocument.RootElement.GetProperty("message").GetProperty("usage");
            await Assert.That(usage.GetProperty("input_tokens").GetDouble()).IsEqualTo(9d);
            await Assert.That(usage.GetProperty("output_tokens").GetDouble()).IsEqualTo(0d);
            await Assert.That(usage.GetProperty("cache_read_input_tokens").GetDouble()).IsEqualTo(0d);
        }

        using (JsonDocument deltaDocument = JsonDocument.Parse(events[deltaIndex].Data))
        {
            JsonElement usage = deltaDocument.RootElement.GetProperty("usage");
            await Assert.That(usage.GetProperty("output_tokens").GetDouble()).IsEqualTo(4d);
            await Assert.That(usage.TryGetProperty("cache_read_input_tokens", out _)).IsFalse();
        }

        await Assert.That(client.Contains("reasoning_tokens", StringComparison.Ordinal)).IsFalse();
    }
}
