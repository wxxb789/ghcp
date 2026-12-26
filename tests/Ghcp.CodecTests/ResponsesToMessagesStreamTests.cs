using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesToMessagesStreamTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ResponsesToMessages/stream", "*.upstream.sse");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task StreamCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ResponsesToMessages", "stream");
        string basePath = Path.Combine(directory, caseName);
        JsonElement meta = CrossWireFixture.Meta(basePath + ".meta.json");
        byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
        (byte[] output, _, _) = await CrossWireFixture.RunResponsesToMessagesStreamAsync(upstream, meta, ct);
        string actual = Encoding.UTF8.GetString(output);
        await CrossWireFixture.AssertSameStreamAsync(caseName, actual, basePath + ".expected.responses.sse", ct);
        if (caseName == "stream-thinking")
        {
            await AssertReasoningCompletionAsync(meta, ct);
        }
    }

    private static async Task AssertReasoningCompletionAsync(JsonElement meta, CancellationToken ct)
    {
        const string redacted =
            """
            event: message_start
            data: {"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"m","content":[],"stop_reason":null,"usage":{"input_tokens":10,"output_tokens":0}}}

            event: content_block_start
            data: {"type":"content_block_start","index":0,"content_block":{"type":"redacted_thinking","data":"x"}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":0}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":5}}

            event: message_stop
            data: {"type":"message_stop"}

            """;
        (byte[] redactedOutput, _, _) = await CrossWireFixture.RunResponsesToMessagesStreamAsync(
            Encoding.UTF8.GetBytes(redacted + "\n"), meta, ct);
        List<(string Event, string Data)> redactedEvents = CrossWireFixture.Events(redactedOutput);
        await Assert.That(redactedEvents.Any(static item =>
            item.Event is "response.reasoning_summary_text.done" or "response.reasoning_summary_part.done"))
            .IsFalse().Because("empty/redacted reasoning must not emit summary .done without .added");
        await Assert.That(redactedEvents.Any(static item => item.Event == "response.output_item.done")).IsTrue();

        const string incomplete =
            """
            event: message_start
            data: {"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"m","content":[],"stop_reason":null,"usage":{"input_tokens":10,"output_tokens":0}}}

            event: content_block_start
            data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"cut"}}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"max_tokens","stop_sequence":null},"usage":{"output_tokens":5}}

            event: message_stop
            data: {"type":"message_stop"}

            """;
        (byte[] incompleteOutput, _, _) = await CrossWireFixture.RunResponsesToMessagesStreamAsync(
            Encoding.UTF8.GetBytes(incomplete + "\n"), meta, ct);
        List<(string Event, string Data)> incompleteEvents = CrossWireFixture.Events(incompleteOutput);
        string described = string.Join("\n", incompleteEvents.Select(static item => item.Event + " " + item.Data));
        await Assert.That(incompleteEvents.Any(static item => item.Event == "response.output_item.done"))
            .IsTrue().Because(described);
        using JsonDocument done = JsonDocument.Parse(
            incompleteEvents.Single(static item => item.Event == "response.output_item.done").Data);
        await Assert.That(done.RootElement.GetProperty("item").GetProperty("type").GetString()).IsEqualTo("reasoning");
        await Assert.That(done.RootElement.GetProperty("item").GetProperty("status").GetString()).IsEqualTo("incomplete");
        await Assert.That(incompleteEvents.Any(static item => item.Event == "response.incomplete"))
            .IsTrue().Because(described);
        using JsonDocument terminal = JsonDocument.Parse(
            incompleteEvents.Single(static item => item.Event == "response.incomplete").Data);
        await Assert.That(terminal.RootElement.GetProperty("response").GetProperty("status").GetString()).IsEqualTo("incomplete");
    }
}
