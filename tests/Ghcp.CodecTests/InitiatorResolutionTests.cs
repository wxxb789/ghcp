using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.JsonRewrite;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class InitiatorResolutionTests
{
    private static CopilotRequestContext Read(params (string Name, string Value)[] headers)
    {
        var dictionary = new HeaderDictionary();
        foreach ((string name, string value) in headers)
        {
            dictionary[name] = value;
        }

        return CopilotRequestContext.Read(dictionary);
    }

    [Test, Timeout(10_000)]
    [Arguments("conversation-agent")]
    [Arguments("conversation-subagent")]
    [Arguments("conversation-background")]
    public async Task AgentInteractionTypesForceAgentInitiator(string interactionType, CancellationToken ct)
    {
        await Assert.That(InitiatorResolution.ResolveInitiator(hasAssistantOrToolTurn: false, interactionType)).IsEqualTo("agent");
        await Assert.That(InitiatorResolution.ResolveInitiator(hasAssistantOrToolTurn: true, interactionType)).IsEqualTo("agent");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UserInteractionTypeForcesUserInitiator(CancellationToken ct)
    {
        await Assert.That(InitiatorResolution.ResolveInitiator(true, "conversation-user")).IsEqualTo("user");
        await Assert.That(InitiatorResolution.ResolveInitiator(false, "conversation-user")).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("weird")]
    public async Task MissingEmptyOrUnknownTypesFallBackToTurnInference(string? interactionType, CancellationToken ct)
    {
        await Assert.That(InitiatorResolution.ResolveInitiator(true, interactionType)).IsEqualTo("agent");
        await Assert.That(InitiatorResolution.ResolveInitiator(false, interactionType)).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UserOnlyRequestDefaultsToUserAndConversationUser(CancellationToken ct)
    {
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(new CopilotRequestContext(), hasAssistantOrToolTurn: false, hasImage: false);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-user");
        await Assert.That(Guid.TryParse(headers["X-Interaction-Id"], out _)).IsTrue();
        await Assert.That(headers.Count).IsEqualTo(3);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AssistantTurnDefaultsToAgentAndConversationAgent(CancellationToken ct)
    {
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(new CopilotRequestContext(), hasAssistantOrToolTurn: true, hasImage: false);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-agent");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExplicitInteractionTypeOverridesTurnInference(CancellationToken ct)
    {
        Dictionary<string, string> agent = InitiatorResolution.BuildChatHeaders(
            new CopilotRequestContext { InteractionType = "conversation-background" },
            hasAssistantOrToolTurn: false,
            hasImage: false);
        await Assert.That(agent["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(agent["X-Interaction-Type"]).IsEqualTo("conversation-background");

        Dictionary<string, string> user = InitiatorResolution.BuildChatHeaders(
            new CopilotRequestContext { InteractionType = "conversation-user" },
            hasAssistantOrToolTurn: true,
            hasImage: false);
        await Assert.That(user["X-Initiator"]).IsEqualTo("user");
        await Assert.That(user["X-Interaction-Type"]).IsEqualTo("conversation-user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExplicitEmptyInteractionTypeSuppressesHeaderAndUsesInference(CancellationToken ct)
    {
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(
            new CopilotRequestContext { InteractionType = string.Empty },
            hasAssistantOrToolTurn: true,
            hasImage: false);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(headers.ContainsKey("X-Interaction-Type")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownInteractionTypeIsSentAndFallsBackToInference(CancellationToken ct)
    {
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(
            new CopilotRequestContext { InteractionType = "weird" },
            hasAssistantOrToolTurn: false,
            hasImage: false);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("weird");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AllClientHeadersAreForwardedIncludingParentAndMachine(CancellationToken ct)
    {
        CopilotRequestContext context = Read(
            ("X-Interaction-Type", "weird"),
            ("X-Agent-Task-Id", "T"),
            ("X-Interaction-Id", "IID"),
            ("X-Parent-Agent-Id", "P"),
            ("X-Client-Machine-Id", "MID"),
            ("X-Client-Session-Id", "CS"),
            ("X-Session-Id", "SS"));
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(context, false, false);
        await Assert.That(headers["X-Agent-Task-Id"]).IsEqualTo("T");
        await Assert.That(headers["X-Interaction-Id"]).IsEqualTo("IID");
        await Assert.That(headers["X-Parent-Agent-Id"]).IsEqualTo("P");
        await Assert.That(headers["X-Client-Machine-Id"]).IsEqualTo("MID");
        await Assert.That(headers["X-Client-Session-Id"]).IsEqualTo("CS");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClientSessionIdWinsOverSessionIdAlias(CancellationToken ct)
    {
        await Assert.That(Read(("x-client-session-id", "CS"), ("x-session-id", "SS")).ClientSessionId).IsEqualTo("CS");
        await Assert.That(Read(("x-session-id", "SS")).ClientSessionId).IsEqualTo("SS");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyClientSessionIdSuppressesTheSessionAliasAndTheHeader(CancellationToken ct)
    {
        CopilotRequestContext context = Read(("x-client-session-id", ""), ("x-session-id", "SS"));
        await Assert.That(context.ClientSessionId).IsEqualTo(string.Empty);
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(context, false, false);
        await Assert.That(headers.ContainsKey("X-Client-Session-Id")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyAgentTaskSuppressesFallback(CancellationToken ct)
    {
        CopilotRequestContext context = Read(("x-agent-task-id", ""));
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(context, false, false);
        await Assert.That(context.AgentTaskId).IsEqualTo(string.Empty);
        await Assert.That(headers.ContainsKey("X-Agent-Task-Id")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyInteractionIdIsNotReplacedWithAUuid(CancellationToken ct)
    {
        CopilotRequestContext context = Read(("x-interaction-id", ""));
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(context, false, false);
        await Assert.That(context.InteractionId).IsEqualTo(string.Empty);
        await Assert.That(headers.ContainsKey("X-Interaction-Id")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FreshUuidIsGeneratedPerCallWhenAbsent(CancellationToken ct)
    {
        CopilotRequestContext context = new();
        string first = InitiatorResolution.BuildChatHeaders(context, false, false)["X-Interaction-Id"];
        string second = InitiatorResolution.BuildChatHeaders(context, false, false)["X-Interaction-Id"];
        await Assert.That(first).IsNotEqualTo(second);
        await Assert.That(Guid.TryParse(first, out _)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VisionHeaderIsSetOnlyWhenHasImage(CancellationToken ct)
    {
        Dictionary<string, string> on = InitiatorResolution.BuildChatHeaders(new CopilotRequestContext(), false, hasImage: true);
        Dictionary<string, string> off = InitiatorResolution.BuildChatHeaders(new CopilotRequestContext(), false, hasImage: false);
        await Assert.That(on["copilot-vision-request"]).IsEqualTo("true");
        await Assert.That(off.ContainsKey("copilot-vision-request")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerAppliesSubagentHeadersOnTopOfClientContext(CancellationToken ct)
    {
        CopilotRequestContext context = Read(("x-interaction-type", "conversation-user"), ("x-session-id", "root"));
        CopilotRequestContext applied = SubagentMarker.Apply(context, Marker("s1", "a1"));
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(applied, false, false);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-subagent");
        await Assert.That(headers["X-Agent-Task-Id"]).IsEqualTo("a1");
        await Assert.That(headers["X-Client-Session-Id"]).IsEqualTo("root");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerDoesNotOverrideAnExplicitAgentTaskHeader(CancellationToken ct)
    {
        CopilotRequestContext context = Read(("x-agent-task-id", "T"), ("x-client-machine-id", "M"));
        CopilotRequestContext applied = SubagentMarker.Apply(context, Marker("s1", "a1"));
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(applied, false, false);
        await Assert.That(headers["X-Agent-Task-Id"]).IsEqualTo("T");
        await Assert.That(headers["X-Client-Session-Id"]).IsEqualTo("s1");
        await Assert.That(headers["X-Client-Machine-Id"]).IsEqualTo("M");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContextReaderTreatsAnAbsentHeaderAsNullAndAnEmptyHeaderAsEmpty(CancellationToken ct)
    {
        CopilotRequestContext context = Read(("x-interaction-type", ""), ("x-parent-agent-id", "P"));
        await Assert.That(context.InteractionType).IsEqualTo(string.Empty);
        await Assert.That(context.AgentTaskId).IsNull();
        await Assert.That(context.InteractionId).IsNull();
        await Assert.That(context.ClientMachineId).IsNull();
        await Assert.That(context.ParentAgentTaskId).IsEqualTo("P");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContextReaderIsCaseInsensitive(CancellationToken ct)
    {
        CopilotRequestContext context = Read(("X-INTERACTION-TYPE", "conversation-agent"), ("X-AGENT-TASK-ID", "A"));
        await Assert.That(context.InteractionType).IsEqualTo("conversation-agent");
        await Assert.That(context.AgentTaskId).IsEqualTo("A");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ParentAndMachineHeadersAreOmittedWhenAbsentOrEmpty(CancellationToken ct)
    {
        Dictionary<string, string> absent = InitiatorResolution.BuildChatHeaders(new CopilotRequestContext(), false, false);
        await Assert.That(absent.ContainsKey("X-Parent-Agent-Id")).IsFalse();
        await Assert.That(absent.ContainsKey("X-Client-Machine-Id")).IsFalse();

        CopilotRequestContext context = Read(("x-parent-agent-id", ""), ("x-client-machine-id", ""));
        Dictionary<string, string> empty = InitiatorResolution.BuildChatHeaders(context, false, false);
        await Assert.That(empty.ContainsKey("X-Parent-Agent-Id")).IsFalse();
        await Assert.That(empty.ContainsKey("X-Client-Machine-Id")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InitiatorFromUpgradedFunctionTurnGetsAgent(CancellationToken ct)
    {
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(new CopilotRequestContext(), hasAssistantOrToolTurn: true, hasImage: false);
        await Assert.That(headers["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(headers["X-Interaction-Type"]).IsEqualTo("conversation-agent");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task HeadersUseTheDocumentedCasing(CancellationToken ct)
    {
        CopilotRequestContext context = Read(
            ("x-interaction-type", "conversation-agent"),
            ("x-agent-task-id", "A"),
            ("x-parent-agent-id", "P"),
            ("x-client-session-id", "C"),
            ("x-interaction-id", "I"),
            ("x-client-machine-id", "M"));
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(context, false, true);
        string[] expected = ["X-Initiator", "X-Interaction-Type", "X-Agent-Task-Id", "X-Parent-Agent-Id", "X-Client-Session-Id", "X-Interaction-Id", "X-Client-Machine-Id", "copilot-vision-request"];
        await Assert.That(string.Join("\n", headers.Keys.Order(StringComparer.Ordinal))).IsEqualTo(string.Join("\n", expected.Order(StringComparer.Ordinal)));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static SubagentMarkerPayload Marker(string sessionId, string agentId)
    {
        using var document = System.Text.Json.JsonDocument.Parse($"{{\"session_id\":\"{sessionId}\",\"agent_id\":\"{agentId}\"}}");
        return SubagentMarkerPayload.FromObject(document.RootElement);
    }
}
