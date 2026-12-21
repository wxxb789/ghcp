using Ghcp.Features.CopilotRequestHeaders;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class ResponsesHeadersTests
{
    private static async Task<Dictionary<string, string>> PlanHeadersAsync(
        string body,
        CancellationToken ct,
        params (string Name, string Value)[] headers)
    {
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(
            body,
            "gpt-4.1",
            true,
            headers.Length == 0 ? null : ResponsesTestKit.Headers(headers),
            ct);
        return new Dictionary<string, string>(result.Plan.Headers, StringComparer.Ordinal);
    }

    private static string BodyWithInput(string inputJson) =>
        """{"model":"gpt-4.1","input":""" + inputJson + "}";

    [Test, Timeout(10_000)]
    public async Task EmptyOrAbsentInputInfersUserWithNoInteractionDefaults(CancellationToken ct)
    {
        foreach (string input in new[] { "[]", "\"hi\"", "null" })
        {
            Dictionary<string, string> headers = await PlanHeadersAsync(BodyWithInput(input), ct);
            await Assert.That(headers["X-Initiator"]).IsEqualTo("user").Because(input);
            await Assert.That(headers.ContainsKey("X-Interaction-Type")).IsFalse().Because(input);
            await Assert.That(headers.ContainsKey("X-Interaction-Id")).IsFalse().Because(input);
        }

        Dictionary<string, string> absent = await PlanHeadersAsync("""{"model":"gpt-4.1"}""", ct);
        await Assert.That(absent["X-Initiator"]).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LastRoleTableDrivesInitiator(CancellationToken ct)
    {
        await Assert.That((await PlanHeadersAsync(BodyWithInput("""[{"role":"user","content":"hi"}]"""), ct))["X-Initiator"]).IsEqualTo("user");
        await Assert.That((await PlanHeadersAsync(BodyWithInput("""[{"role":"assistant","content":"hi"}]"""), ct))["X-Initiator"]).IsEqualTo("agent");
        await Assert.That((await PlanHeadersAsync(BodyWithInput("""[{"role":"system","content":"hi"}]"""), ct))["X-Initiator"]).IsEqualTo("user");
        await Assert.That((await PlanHeadersAsync(BodyWithInput("""[{"role":"developer","content":"hi"}]"""), ct))["X-Initiator"]).IsEqualTo("user");
        await Assert.That((await PlanHeadersAsync(BodyWithInput("""[{"type":"function_call_output","call_id":null,"output":"x"}]"""), ct))["X-Initiator"]).IsEqualTo("agent");
        await Assert.That((await PlanHeadersAsync(BodyWithInput("""[{"type":"reasoning","summary":[]}]"""), ct))["X-Initiator"]).IsEqualTo("agent");
        await Assert.That((await PlanHeadersAsync(BodyWithInput("""[{"type":"item_reference","id":"x"},{"role":"user","content":"hi"}]"""), ct))["X-Initiator"]).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LastItemWinsOverEarlierAssistantTurn(CancellationToken ct)
    {
        Dictionary<string, string> headers = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"assistant","content":"a"},{"role":"user","content":"u"}]"""),
            ct);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InteractionTypeOverridesInferenceBothWays(CancellationToken ct)
    {
        Dictionary<string, string> forcedAgent = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("x-interaction-type", "conversation-agent"));
        await Assert.That(forcedAgent["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(forcedAgent["X-Interaction-Type"]).IsEqualTo("conversation-agent");

        Dictionary<string, string> forcedUser = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"assistant","content":"hi"}]"""),
            ct,
            ("x-interaction-type", "conversation-user"));
        await Assert.That(forcedUser["X-Initiator"]).IsEqualTo("user");
        await Assert.That(forcedUser["X-Interaction-Type"]).IsEqualTo("conversation-user");

        foreach (string interaction in new[] { "conversation-background", "conversation-subagent" })
        {
            Dictionary<string, string> agent = await PlanHeadersAsync(
                BodyWithInput("""[{"role":"user","content":"hi"}]"""),
                ct,
                ("x-interaction-type", interaction));
            await Assert.That(agent["X-Initiator"]).IsEqualTo("agent").Because(interaction);
        }

        Dictionary<string, string> unknown = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"assistant","content":"hi"}]"""),
            ct,
            ("x-interaction-type", "custom-type"));
        await Assert.That(unknown["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(unknown["X-Interaction-Type"]).IsEqualTo("custom-type");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SixClientContextHeadersAreForwarded(CancellationToken ct)
    {
        Dictionary<string, string> headers = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("x-interaction-type", "conversation-user"),
            ("x-agent-task-id", "task"),
            ("x-parent-agent-id", "parent"),
            ("x-client-session-id", "session"),
            ("x-interaction-id", "iid"),
            ("x-client-machine-id", "machine"));
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-user");
        await Assert.That(headers["X-Agent-Task-Id"]).IsEqualTo("task");
        await Assert.That(headers["X-Parent-Agent-Id"]).IsEqualTo("parent");
        await Assert.That(headers["X-Client-Session-Id"]).IsEqualTo("session");
        await Assert.That(headers["X-Interaction-Id"]).IsEqualTo("iid");
        await Assert.That(headers["X-Client-Machine-Id"]).IsEqualTo("machine");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SessionAliasAndClientSessionPrecedence(CancellationToken ct)
    {
        Dictionary<string, string> alias = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("x-session-id", "alias-session"));
        await Assert.That(alias["X-Client-Session-Id"]).IsEqualTo("alias-session");

        Dictionary<string, string> both = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("x-client-session-id", "explicit"),
            ("x-session-id", "alias"));
        await Assert.That(both["X-Client-Session-Id"]).IsEqualTo("explicit");

        Dictionary<string, string> empty = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("x-session-id", ""));
        await Assert.That(empty.ContainsKey("X-Client-Session-Id")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerOverridesConversationUserAndSuppliesIds(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":[{"type":"message","role":"user","content":"hello __SUBAGENT_MARKER__{\"agent_id\":\"agent-1\",\"session_id\":\"sess-1\"}"}]}
            """;
        Dictionary<string, string> headers = await PlanHeadersAsync(
            body,
            ct,
            ("x-interaction-type", "conversation-user"),
            ("x-session-id", "root-session"));
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-subagent");
        await Assert.That(headers["X-Agent-Task-Id"]).IsEqualTo("agent-1");
        await Assert.That(headers["X-Client-Session-Id"]).IsEqualTo("root-session");
        await Assert.That(headers["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerDoesNotOverrideClientTaskOrEmptySession(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":[{"type":"message","role":"user","content":"__SUBAGENT_MARKER__{\"agent_id\":\"agent-1\",\"session_id\":\"sess-1\"}"}]}
            """;
        Dictionary<string, string> headers = await PlanHeadersAsync(
            body,
            ct,
            ("x-agent-task-id", "client-task"),
            ("x-client-session-id", ""));
        await Assert.That(headers["X-Agent-Task-Id"]).IsEqualTo("client-task");
        await Assert.That(headers.ContainsKey("X-Client-Session-Id")).IsFalse();
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-subagent");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UntypedMessageMarkerIsNotScanned(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":[{"role":"user","content":"__SUBAGENT_MARKER__{\"agent_id\":\"a\",\"session_id\":\"s\"}"}]}
            """;
        Dictionary<string, string> headers = await PlanHeadersAsync(body, ct);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(headers.ContainsKey("X-Interaction-Type")).IsFalse();
        await Assert.That(headers.ContainsKey("X-Agent-Task-Id")).IsFalse();
        await Assert.That(headers.ContainsKey("X-Client-Session-Id")).IsFalse();
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        await Assert.That(rewritten.Contains("__SUBAGENT_MARKER__", StringComparison.Ordinal)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VisionHeaderForMessageImageAndFileIdImage(CancellationToken ct)
    {
        Dictionary<string, string> dataUrl = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":[{"type":"input_image","image_url":"data:image/png;base64,aGk="}]}]"""),
            ct);
        await Assert.That(dataUrl["copilot-vision-request"]).IsEqualTo("true");
        Dictionary<string, string> fileId = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":[{"type":"input_image","file_id":"f"}]}]"""),
            ct);
        await Assert.That(fileId["copilot-vision-request"]).IsEqualTo("true");
        Dictionary<string, string> text = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":[{"type":"input_text","text":"hi"}]}]"""),
            ct);
        await Assert.That(text.ContainsKey("copilot-vision-request")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VisionHeaderIgnoresFunctionCallOutputImages(CancellationToken ct)
    {
        Dictionary<string, string> headers = await PlanHeadersAsync(
            BodyWithInput("""[{"type":"function_call","call_id":"c","name":"f","arguments":"{}"},{"type":"function_call_output","call_id":"c","output":[{"type":"input_image","image_url":"data:image/png;base64,aGk="}]}]"""),
            ct);
        await Assert.That(headers.ContainsKey("copilot-vision-request")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RemovedItemsDoNotDriveHeaders(CancellationToken ct)
    {
        Dictionary<string, string> headers = await PlanHeadersAsync(
            BodyWithInput("""[{"type":"item_reference","id":"x"},{"role":"assistant","content":"a"},{"type":"item_reference","id":"y"}]"""),
            ct);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("agent");
        Dictionary<string, string> noSurvivors = await PlanHeadersAsync(
            BodyWithInput("""[{"type":"item_reference","id":"x"}]"""),
            ct);
        await Assert.That(noSurvivors["X-Initiator"]).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClientOpenAiAndCustomInitiatorHeadersAreNotForwarded(CancellationToken ct)
    {
        Dictionary<string, string> headers = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("openai-beta", "responses=v1"),
            ("openai-organization", "org"),
            ("x-initiator", "agent"),
            ("user-agent", "client/1"),
            ("x-interaction-id", "iid"));
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(headers.ContainsKey("openai-beta")).IsFalse();
        await Assert.That(headers.ContainsKey("openai-organization")).IsFalse();
        await Assert.That(headers.ContainsKey("user-agent")).IsFalse();
        await Assert.That(headers.ContainsKey("x-initiator")).IsFalse();
        await Assert.That(headers["X-Interaction-Id"]).IsEqualTo("iid");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResourceContextHeadersOmitInitiatorAndVision(CancellationToken ct)
    {
        var context = CopilotRequestContext.Read(ResponsesTestKit.Headers(
            ("x-interaction-type", "conversation-user"),
            ("x-agent-task-id", "task"),
            ("x-session-id", "session"),
            ("x-interaction-id", "iid")));
        Dictionary<string, string> headers = InitiatorResolution.BuildResponsesContextHeaders(context);
        await Assert.That(headers.ContainsKey("X-Initiator")).IsFalse();
        await Assert.That(headers.ContainsKey("copilot-vision-request")).IsFalse();
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-user");
        await Assert.That(headers["X-Agent-Task-Id"]).IsEqualTo("task");
        await Assert.That(headers["X-Client-Session-Id"]).IsEqualTo("session");
        await Assert.That(headers["X-Interaction-Id"]).IsEqualTo("iid");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyContextHeadersAreSuppressed(CancellationToken ct)
    {
        Dictionary<string, string> headers = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("x-interaction-type", ""),
            ("x-agent-task-id", ""),
            ("x-parent-agent-id", ""),
            ("x-client-session-id", ""),
            ("x-interaction-id", ""),
            ("x-client-machine-id", ""));
        await Assert.That(headers.Count).IsEqualTo(1);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InteractionTypeAloneDoesNotCreateInteractionIdDefault(CancellationToken ct)
    {
        Dictionary<string, string> headers = await PlanHeadersAsync(
            BodyWithInput("""[{"role":"user","content":"hi"}]"""),
            ct,
            ("x-interaction-type", "conversation-agent"));
        await Assert.That(headers.ContainsKey("X-Interaction-Id")).IsFalse();
        await Assert.That(headers.ContainsKey("X-Agent-Task-Id")).IsFalse();
        await Assert.That(headers.ContainsKey("X-Parent-Agent-Id")).IsFalse();
        await Assert.That(headers.ContainsKey("X-Client-Machine-Id")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
