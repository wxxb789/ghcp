using System.Buffers;
using System.Text;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Sse;

namespace Ghcp.CodecTests;

/// <summary>
/// The function-call arguments whitespace guard (ghc-proxy `function-call-stream-guard.ts`): the exact
/// trip boundaries, the cross-delta carry, the JSON string context and the frames a trip leaves.
/// </summary>
public sealed class MessagesToResponsesGuardTests
{
    [Test, Timeout(10_000)]
    public async Task StructuralRunOfTwentyDoesNotTrip(CancellationToken ct)
    {
        RunState state = default;
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, new string(' ', 20)))
            .IsFalse();
        await Assert.That(state.ConsecutiveWhitespaceCount).IsEqualTo(20);
    }

    [Test, Timeout(10_000)]
    public async Task StructuralRunOfTwentyOneTrips(CancellationToken ct)
    {
        RunState state = default;
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, new string(' ', 21)))
            .IsTrue();
        await Assert.That(state.ConsecutiveWhitespaceCount).IsEqualTo(21);
    }

    [Test, Timeout(10_000)]
    public async Task RunAcrossDeltasTrips(CancellationToken ct)
    {
        var decoder = new CopilotResponsesSseDecoder();
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        Decode(decoder, encoder, Frame("response.created",
            """{"type":"response.created","response":{"id":"resp_fixture","model":"mock-responses-only"}}"""));
        Decode(decoder, encoder, Frame("response.output_item.added",
            """{"type":"response.output_item.added","output_index":0,"item":{"type":"function_call","call_id":"call_1","name":"lookup","arguments":""}}"""));
        Decode(decoder, encoder, Frame("response.function_call_arguments.delta",
            """{"type":"response.function_call_arguments.delta","output_index":0,"delta":"          "}"""));
        await Assert.That(decoder.IsCompleted).IsFalse();
        Decode(decoder, encoder, Frame("response.function_call_arguments.delta",
            """{"type":"response.function_call_arguments.delta","output_index":0,"delta":"           "}"""));
        await Assert.That(decoder.IsCompleted).IsTrue();
        List<(string Event, string Data)> events = MessagesToResponsesFixture.Events(output.WrittenMemory);
        await Assert.That(events.Exists(static item => item.Event == "error")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task InStringRunOfTwoHundredFiftySixDoesNotTrip(CancellationToken ct)
    {
        RunState state = default;
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(
            ref state, "\"" + new string(' ', 256) + "\"")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InStringRunOfTwoHundredFiftySevenTrips(CancellationToken ct)
    {
        RunState state = default;
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, "\""))
            .IsFalse();
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, new string(' ', 257)))
            .IsTrue();
        await Assert.That(state.InString).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task EscapedQuoteKeepsTheStringAndResetsTheRun(CancellationToken ct)
    {
        RunState state = default;
        ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, "\"" + new string(' ', 10));
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(
            ref state, "\\\"" + new string(' ', 10))).IsFalse();
        await Assert.That(state.InString).IsTrue();
        await Assert.That(state.ConsecutiveWhitespaceCount).IsEqualTo(10);
    }

    [Test, Timeout(10_000)]
    public async Task BackslashResetsTheRun(CancellationToken ct)
    {
        RunState state = default;
        ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, "\"" + new string(' ', 5));
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(
            ref state, "\\" + new string(' ', 5))).IsFalse();
        await Assert.That(state.InString).IsTrue();
        // The escaped character consumes the run reset; the remaining four spaces restart it.
        await Assert.That(state.ConsecutiveWhitespaceCount).IsEqualTo(4);
    }

    [Test, Timeout(10_000)]
    public async Task QuoteTogglesTheWhitespaceContext(CancellationToken ct)
    {
        RunState state = default;
        ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, "\"x\"" + new string(' ', 20));
        await Assert.That(state.InString).IsFalse();
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, " ")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CarriageReturnLineFeedAndTabAreStructuralWhitespace(CancellationToken ct)
    {
        RunState state = default;
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(
            ref state, new string('\t', 6) + new string('\r', 7) + new string('\n', 7))).IsFalse();
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, "\t")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task OtherWhitespaceIsContentNotWhitespace(CancellationToken ct)
    {
        RunState state = default;
        ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, new string(' ', 20));
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, "\f")).IsFalse();
        await Assert.That(state.ConsecutiveWhitespaceCount).IsEqualTo(0);
        await Assert.That(ResponsesFunctionCallGuard.UpdateWhitespaceRunState(ref state, new string(' ', 20)))
            .IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TripClosesEveryOpenBlockAndNothingFollows(CancellationToken ct)
    {
        var decoder = new CopilotResponsesSseDecoder();
        var output = new ArrayBufferWriter<byte>();
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        Decode(decoder, encoder, Frame("response.created",
            """{"type":"response.created","response":{"id":"resp_fixture","model":"mock-responses-only"}}"""));
        Decode(decoder, encoder, Frame("response.output_item.added",
            """{"type":"response.output_item.added","output_index":0,"item":{"type":"function_call","call_id":"call_1","name":"lookup","arguments":""}}"""));
        // 21 structural spaces after the colon: a run outside a JSON string, past the 20 limit.
        string arguments = "{\"q\":" + new string(' ', 21) + "\"x\"}";
        Decode(decoder, encoder, Frame(
            "response.function_call_arguments.delta",
            "{\"type\":\"response.function_call_arguments.delta\",\"output_index\":0,\"delta\":\""
            + arguments.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"}"));
        decoder.Complete(encoder.Write);

        List<(string Event, string Data)> events = MessagesToResponsesFixture.Events(output.WrittenMemory);
        int stop = events.FindIndex(static item => item.Event == "content_block_stop");
        int error = events.FindIndex(static item => item.Event == "error");
        await Assert.That(stop).IsGreaterThanOrEqualTo(0);
        await Assert.That(error).IsEqualTo(stop + 1);
        await Assert.That(events.Count).IsEqualTo(error + 1);
        await Assert.That(events[error].Data).Contains(ResponsesFunctionCallGuard.TripMessage);
        await Assert.That(events.Exists(static item => item.Event is "message_delta" or "message_stop")).IsFalse();
    }

    private static ReadOnlyMemory<byte> Frame(string eventName, string data) =>
        Encoding.UTF8.GetBytes($"event: {eventName}\ndata: {data}\n\n");

    private static void Decode(
        CopilotResponsesSseDecoder decoder,
        AnthropicMessagesStreamEncoder encoder,
        ReadOnlyMemory<byte> frame)
    {
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(frame));
        while (frames.TryRead(ref reader, out SseFrame parsed, isFinalBlock: true))
        {
            decoder.DecodeFrame(parsed.Event, parsed.Data, encoder.Write);
        }
    }
}
