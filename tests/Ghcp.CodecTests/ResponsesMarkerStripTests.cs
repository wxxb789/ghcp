using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class ResponsesMarkerStripTests
{
    private const string Marker = "__SUBAGENT_MARKER__{\"agent_id\":\"a\",\"session_id\":\"s\"}";

    private static async Task<string> RewriteAsync(string input, CancellationToken ct) =>
        await ResponsesTestKit.RewriteCreateAsync(
            """{"model":"gpt-4.1","input":""" + input + "}",
            "gpt-4.1",
            true,
            null,
            ct);

    [Test, Timeout(10_000)]
    public async Task InstructionsMarkerIsStrippedAndEmptiedInstructionsRemoved(CancellationToken ct)
    {
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(
            """{"model":"gpt-4.1","instructions":"hello __SUBAGENT_MARKER__{\"agent_id\":\"a\"}","input":"hi"}""",
            "gpt-4.1",
            true,
            null,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("instructions").GetString()).IsEqualTo("hello");

        string emptied = await ResponsesTestKit.RewriteCreateAsync(
            """{"model":"gpt-4.1","instructions":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}","input":"hi"}""",
            "gpt-4.1",
            true,
            null,
            ct);
        using JsonDocument emptiedDoc = JsonDocument.Parse(emptied);
        await Assert.That(emptiedDoc.RootElement.TryGetProperty("instructions", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StringInputMarkerStripEmptiedBecomesNull(CancellationToken ct)
    {
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(
            """{"model":"gpt-4.1","input":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}"}""",
            "gpt-4.1",
            true,
            null,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("input").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TypedMessageStringContentMarkerIsStrippedAndEmptyItemRemoved(CancellationToken ct)
    {
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(
            """{"model":"gpt-4.1","input":[{"type":"message","role":"user","content":"hello __SUBAGENT_MARKER__{\"agent_id\":\"a\"}"},{"type":"message","role":"user","content":"__SUBAGENT_MARKER__{\"agent_id\":\"b\"}"}]}""",
            "gpt-4.1",
            true,
            null,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement input = document.RootElement.GetProperty("input");
        await Assert.That(input.GetArrayLength()).IsEqualTo(1);
        await Assert.That(input[0].GetProperty("content").GetString()).IsEqualTo("hello");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TypedMessageContentPartsEmptyTextRemovedAndEmptyItemRemoved(CancellationToken ct)
    {
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(
            """{"model":"gpt-4.1","input":[{"type":"message","role":"user","content":[{"type":"input_text","text":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}"},{"type":"input_text","text":"keep"}]},{"type":"message","role":"user","content":[{"type":"output_text","text":"__SUBAGENT_MARKER__{\"agent_id\":\"b\"}"}]}]}""",
            "gpt-4.1",
            true,
            null,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement input = document.RootElement.GetProperty("input");
        await Assert.That(input.GetArrayLength()).IsEqualTo(1);
        JsonElement content = input[0].GetProperty("content");
        await Assert.That(content.GetArrayLength()).IsEqualTo(1);
        await Assert.That(content[0].GetProperty("text").GetString()).IsEqualTo("keep");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OriginallyEmptyTypedMessageAndEmptyTextPartAreRemoved(CancellationToken ct)
    {
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(
            """{"model":"gpt-4.1","input":[{"type":"message","role":"user","content":""},{"type":"message","role":"user","content":[{"type":"input_text","text":""},{"type":"input_image","file_id":"f"}]}]}""",
            "gpt-4.1",
            true,
            null,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement input = document.RootElement.GetProperty("input");
        await Assert.That(input.GetArrayLength()).IsEqualTo(1);
        await Assert.That(input[0].GetProperty("content").GetArrayLength()).IsEqualTo(1);
        await Assert.That(input[0].GetProperty("content")[0].GetProperty("type").GetString()).IsEqualTo("input_image");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UntypedMessageMarkerAndEmptyPartsAreNotScanned(CancellationToken ct)
    {
        string rewritten = await RewriteAsync(
            """[{"role":"user","content":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}"},{"role":"user","content":[{"type":"input_text","text":""}]}]""",
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement input = document.RootElement.GetProperty("input");
        await Assert.That(input.GetArrayLength()).IsEqualTo(2);
        await Assert.That(input[0].GetProperty("content").GetString()).Contains("__SUBAGENT_MARKER__", StringComparison.Ordinal);
        await Assert.That(input[1].GetProperty("content").GetArrayLength()).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonMessageItemsAreNotScannedForMarkers(CancellationToken ct)
    {
        string rewritten = await RewriteAsync(
            """[{"type":"function_call_output","call_id":null,"output":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}"},{"type":"item_reference","id":"x"}]""",
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement input = document.RootElement.GetProperty("input");
        await Assert.That(input.GetArrayLength()).IsEqualTo(1);
        await Assert.That(input[0].GetProperty("output").GetString()).Contains("__SUBAGENT_MARKER__", StringComparison.Ordinal);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ReminderWrapperAroundMarkerIsRemovedAndTextJoined(CancellationToken ct)
    {
        const string text = "before <system-reminder>__SUBAGENT_MARKER__{\"agent_id\":\"a\"}</system-reminder> after";
        string escaped = text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        string body = "{\"model\":\"gpt-4.1\",\"input\":[{\"type\":\"message\",\"role\":\"user\",\"content\":\"" + escaped + "\"}]}";
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(
            body,
            "gpt-4.1",
            true,
            null,
            ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("input")[0].GetProperty("content").GetString()).IsEqualTo("before\nafter");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerTextWithoutMarkerLeavesContentUnchanged(CancellationToken ct)
    {
        string rewritten = await RewriteAsync("""[{"type":"message","role":"user","content":"plain"}]""", ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("input")[0].GetProperty("content").GetString()).IsEqualTo("plain");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static string MessagesBody(int count, bool markerLast)
    {
        var builder = new StringBuilder("{\"model\":\"gpt-4.1\",\"input\":[");
        for (int index = 0; index < count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            string content = markerLast && index == count - 1
                ? "x __SUBAGENT_MARKER__{\\\"agent_id\\\":\\\"a\\\"}"
                : "message " + index;
            builder.Append("{\"type\":\"message\",\"role\":\"user\",\"content\":\"").Append(content).Append("\"}");
        }

        return builder.Append("]}").ToString();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerRewriteOpTableIsConstantAndScalesLinearlyWithMessageCount(CancellationToken ct)
    {
        ResponsesTestKit.PlanResult small = await ResponsesTestKit.CreatePlanAsync(
            MessagesBody(10, markerLast: false), "gpt-4.1", true, null, ct);
        ResponsesTestKit.PlanResult large = await ResponsesTestKit.CreatePlanAsync(
            MessagesBody(10_000, markerLast: false), "gpt-4.1", true, null, ct);
        await Assert.That(large.Plan.RequestOps.Count).IsEqualTo(small.Plan.RequestOps.Count);
        await Assert.That(large.Plan.RequestOps.Count(static op =>
            op.Kind == JsonRewriteOpKind.RewriteString && op.Path.Text == "input[*].content")).IsEqualTo(1);
        await Assert.That(large.Plan.RequestOps.Count(static op =>
            op.Kind == JsonRewriteOpKind.RewriteString && op.Path.Text == "input[*].content[*].text")).IsEqualTo(1);

        ResponsesTestKit.PlanResult marked = await ResponsesTestKit.CreatePlanAsync(
            MessagesBody(100, markerLast: true), "gpt-4.1", true, null, ct);
        await Assert.That(marked.Plan.RequestOps.Count).IsEqualTo(small.Plan.RequestOps.Count);

        string markedBody = MessagesBody(1_000, markerLast: true);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(markedBody, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement input = document.RootElement.GetProperty("input");
        await Assert.That(input.GetArrayLength()).IsEqualTo(1_000);
        await Assert.That(input[0].GetProperty("content").GetString()).IsEqualTo("message 0");
        await Assert.That(input[999].GetProperty("content").GetString()).IsEqualTo("x");

        string largeBody = MessagesBody(10_000, markerLast: true);
        byte[] largeBytes = Encoding.UTF8.GetBytes(largeBody);
        ResponsesTestKit.PlanResult largeMarked = await ResponsesTestKit.CreatePlanAsync(
            largeBody,
            "gpt-4.1",
            true,
            null,
            ct);
        await Assert.That(largeMarked.Plan.RequestOps.Count).IsEqualTo(small.Plan.RequestOps.Count);
        using var buffer = new JsonRewriteBuffer(largeBytes.Length + 64);
        JsonRewriteResult largeRewritten = JsonStreamRewriter.RewriteInto(
            largeBytes,
            largeMarked.Plan.RequestOps,
            largeMarked.Facts.GenericFacts,
            headers: null,
            buffer);
        using JsonDocument largeDocument = JsonDocument.Parse(largeRewritten.Body);
        JsonElement largeInput = largeDocument.RootElement.GetProperty("input");
        await Assert.That(largeInput.GetArrayLength()).IsEqualTo(10_000);
        await Assert.That(largeInput[9_999].GetProperty("content").GetString()).IsEqualTo("x");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamingAndDomAgreeWhenMarkerRemovalPrecedesInputFilter(CancellationToken ct)
    {
        const string markerItem = """{"type":"message","role":"user","content":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}"}""";
        const string keepItem = """{"type":"message","role":"user","content":"keep"}""";
        foreach (string filteredItem in new[]
        {
            """{"type":"item_reference","id":"r1"}""",
            """{"type":"function_call_output","call_id":"orphan","output":"x"}""",
        })
        {
            string body = """{"model":"gpt-4.1","input":[""" + markerItem + "," + filteredItem + "," + keepItem + "]}";
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            ResponsesTestKit.PlanResult planResult = await ResponsesTestKit.CreatePlanAsync(
                body,
                "gpt-4.1",
                true,
                null,
                ct);
            using var buffer = new JsonRewriteBuffer(Math.Max(256, bytes.Length + 64));
            JsonRewriteResult streaming = JsonStreamRewriter.RewriteInto(
                bytes,
                planResult.Plan.RequestOps,
                planResult.Facts.GenericFacts,
                headers: null,
                buffer);
            JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(
                planResult.Facts.Root,
                bytes,
                planResult.Facts.HadBom,
                planResult.Plan.RequestOps,
                planResult.Facts.GenericFacts);
            string streamingText = Encoding.UTF8.GetString(streaming.Body.Span);
            string domText = Encoding.UTF8.GetString(dom.Body.Span);
            await Assert.That(streaming.BodyChanged).IsEqualTo(dom.BodyChanged);
            await Assert.That(FixtureJson.CanonicalEqual(streamingText, domText))
                .IsTrue()
                .Because($"{filteredItem}: streaming {streamingText} dom {domText}");
            using JsonDocument document = JsonDocument.Parse(domText);
            JsonElement input = document.RootElement.GetProperty("input");
            await Assert.That(input.GetArrayLength()).IsEqualTo(1);
            await Assert.That(input[0].GetProperty("content").GetString()).IsEqualTo("keep");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
