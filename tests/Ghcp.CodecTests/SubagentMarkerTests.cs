using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class SubagentMarkerTests
{
    private const string Marker = "__SUBAGENT_MARKER__";

    private static SubagentMarkerPayload ParsePayload(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return SubagentMarkerPayload.FromObject(document.RootElement);
    }

    [Test, Timeout(10_000)]
    public async Task StripsAMarkerInsideTheReminderAndCollapsesToNewline(CancellationToken ct)
    {
        string text = "before <system-reminder>\n__SUBAGENT_MARKER__{\"session_id\":\"s1\"}\n</system-reminder> after";
        string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? marker);
        await Assert.That(stripped).IsEqualTo("before\nafter");
        await Assert.That(marker!.SessionId.Text).IsEqualTo("s1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task KeepsOnlyTheFirstMarkerPerText(CancellationToken ct)
    {
        string text = $"a {Marker}{{\"session_id\":\"first\"}} b {Marker}{{\"session_id\":\"second\"}} c";
        string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? marker);
        await Assert.That(marker!.SessionId.Text).IsEqualTo("first");
        await Assert.That(stripped).Contains("second");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ReminderRangeUsesTheLastOpenTagBeforeTheMarker(CancellationToken ct)
    {
        string text = "<system-reminder>A</system-reminder> mid <system-reminder> __SUBAGENT_MARKER__{\"session_id\":\"r\"} </system-reminder> end";
        string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? marker);
        await Assert.That(marker!.SessionId.Text).IsEqualTo("r");
        await Assert.That(stripped).IsEqualTo("<system-reminder>A</system-reminder> mid\nend");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MissingClosingReminderRemovesOnlyTheMarker(CancellationToken ct)
    {
        string stripped = SubagentMarkerText.Strip("<system-reminder> __SUBAGENT_MARKER__{\"session_id\":\"r\"} tail", out SubagentMarkerPayload? marker);
        await Assert.That(marker!.SessionId.Text).IsEqualTo("r");
        await Assert.That(stripped).IsEqualTo("<system-reminder>\ntail");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task JsWhitespaceSetDiffersFromDotNetAtFeff0085And180E(CancellationToken ct)
    {
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\uFEFF')).IsTrue();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u0085')).IsFalse();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u180E')).IsFalse();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u00A0')).IsTrue();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u2028')).IsTrue();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u2029')).IsTrue();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u202F')).IsTrue();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u205F')).IsTrue();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u3000')).IsTrue();
        await Assert.That(SubagentMarkerText.IsJsWhitespace('\u1680')).IsTrue();

        string text = "\uFEFFa\u0085 " + Marker + "{\"session_id\":\"s\"} \u0085\u00A0\u2028\u180Eb";
        string stripped = SubagentMarkerText.Strip(text, out _);
        await Assert.That(stripped).IsEqualTo("\uFEFFa\u0085\n\u0085\u00A0\u2028\u180Eb");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerWithoutAnObjectOrWithBadJsonIsNotAMarker(CancellationToken ct)
    {
        await Assert.That(SubagentMarkerText.TryFind("q __SUBAGENT_MARKER__[1] tail", out _)).IsFalse();
        await Assert.That(SubagentMarkerText.TryFind("q __SUBAGENT_MARKER__{bad} tail", out _)).IsFalse();
        await Assert.That(SubagentMarkerText.TryFind("q __SUBAGENT_MARKER__ no brace", out _)).IsFalse();
        await Assert.That(SubagentMarkerText.TryFind("plain text", out _)).IsFalse();
        await Assert.That(SubagentMarkerText.TryFind("q __SUBAGENT_MARKER__{bad} {good} t", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerSearchSkipsToTheNextOpenBraceLikeIndexOf(CancellationToken ct)
    {
        SubagentMarkerText.TryFind("q __SUBAGENT_MARKER__null {\"session_id\":\"x\"} z", out SubagentMarkerPayload? marker);
        await Assert.That(marker!.SessionId.Text).IsEqualTo("x");
        string stripped = SubagentMarkerText.Strip("q __SUBAGENT_MARKER__null {\"session_id\":\"x\"} z", out _);
        await Assert.That(stripped).IsEqualTo("q\nz");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BracesAndQuotesInsideStringsDoNotEndTheObjectEarly(CancellationToken ct)
    {
        string text = Marker + "{\"session_id\":\"a}b\\\"c\",\"agent_id\":\"x\"} tail";
        SubagentMarkerText.TryFind(text, out SubagentMarkerPayload? marker);
        await Assert.That(marker!.SessionId.Text).IsEqualTo("a}b\"c");
        await Assert.That(marker!.AgentId.Text).IsEqualTo("x");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerOnlyRemovesTheWholeSystemReminder(CancellationToken ct)
    {
        string text = "sys <system-reminder>__SUBAGENT_MARKER__{\"session_id\":\"p\"}</system-reminder>";
        string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? marker);
        await Assert.That(marker!.SessionId.Text).IsEqualTo("p");
        await Assert.That(stripped).IsEqualTo("sys");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyUsesMarkerDefaultsWhenHeadersAreAbsent(CancellationToken ct)
    {
        CopilotRequestContext context = SubagentMarker.Apply(new CopilotRequestContext(), ParsePayload("""{"session_id":"s1","agent_id":"a1","agent_type":"t"}"""));
        await Assert.That(context.InteractionType).IsEqualTo("conversation-subagent");
        await Assert.That(context.AgentTaskId).IsEqualTo("a1");
        await Assert.That(context.ClientSessionId).IsEqualTo("s1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyFallsBackFromNullAgentIdToSessionId(CancellationToken ct)
    {
        CopilotRequestContext context = SubagentMarker.Apply(new CopilotRequestContext(), ParsePayload("""{"session_id":"s1","agent_id":null}"""));
        await Assert.That(context.AgentTaskId).IsEqualTo("s1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments("0")]
    [Arguments("false")]
    [Arguments("\"\"")]
    public async Task ApplyChoosesAFalsyNonNullAgentIdAndThenSuppressesTheHeader(string literal, CancellationToken ct)
    {
        CopilotRequestContext context = SubagentMarker.Apply(new CopilotRequestContext(), ParsePayload($"{{\"session_id\":\"s1\",\"agent_id\":{literal}}}"));
        await Assert.That(context.AgentTaskId).IsEqualTo(string.Empty);
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(context, hasAssistantOrToolTurn: false, hasImage: false);
        await Assert.That(headers.ContainsKey("X-Agent-Task-Id")).IsFalse();
        await Assert.That(headers["X-Client-Session-Id"]).IsEqualTo("s1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyStringifiesNonStringMarkerValuesWithJsRules(CancellationToken ct)
    {
        CopilotRequestContext number = SubagentMarker.Apply(new CopilotRequestContext(), ParsePayload("""{"session_id":7}"""));
        CopilotRequestContext array = SubagentMarker.Apply(new CopilotRequestContext(), ParsePayload("""{"session_id":[1,"a",null]}"""));
        CopilotRequestContext obj = SubagentMarker.Apply(new CopilotRequestContext(), ParsePayload("""{"session_id":{"a":1}}"""));
        await Assert.That(number.AgentTaskId).IsEqualTo("7");
        await Assert.That(number.ClientSessionId).IsEqualTo("7");
        await Assert.That(array.AgentTaskId).IsEqualTo("1,a,");
        await Assert.That(obj.AgentTaskId).IsEqualTo("[object Object]");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments("conversation-user")]
    [Arguments("")]
    [Arguments(null)]
    public async Task ApplyBecomesSubagentForAbsentEmptyOrUserInteractionType(string? interactionType, CancellationToken ct)
    {
        var context = new CopilotRequestContext { InteractionType = interactionType };
        CopilotRequestContext applied = SubagentMarker.Apply(context, ParsePayload("""{"session_id":"s"}"""));
        await Assert.That(applied.InteractionType).IsEqualTo("conversation-subagent");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyKeepsExplicitOtherInteractionTypes(CancellationToken ct)
    {
        var context = new CopilotRequestContext { InteractionType = "conversation-agent" };
        await Assert.That(SubagentMarker.Apply(context, ParsePayload("""{"session_id":"s"}""")).InteractionType).IsEqualTo("conversation-agent");

        var weird = new CopilotRequestContext { InteractionType = "weird" };
        await Assert.That(SubagentMarker.Apply(weird, ParsePayload("""{"session_id":"s"}""")).InteractionType).IsEqualTo("weird");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyHeaderValuesWinEvenWhenPresentButEmpty(CancellationToken ct)
    {
        var emptyAgent = new CopilotRequestContext { AgentTaskId = string.Empty, ClientSessionId = string.Empty };
        CopilotRequestContext applied = SubagentMarker.Apply(emptyAgent, ParsePayload("""{"session_id":"s","agent_id":"a"}"""));
        await Assert.That(applied.AgentTaskId).IsEqualTo(string.Empty);
        await Assert.That(applied.ClientSessionId).IsEqualTo(string.Empty);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyWithEmptyObjectStillSetsSubagentTypeWithoutTaskOrSession(CancellationToken ct)
    {
        CopilotRequestContext context = SubagentMarker.Apply(new CopilotRequestContext(), ParsePayload("{}"));
        await Assert.That(context.InteractionType).IsEqualTo("conversation-subagent");
        await Assert.That(context.AgentTaskId).IsNull();
        await Assert.That(context.ClientSessionId).IsNull();
        Dictionary<string, string> headers = InitiatorResolution.BuildChatHeaders(context, false, false);
        await Assert.That(headers.ContainsKey("X-Agent-Task-Id")).IsFalse();
        await Assert.That(headers.ContainsKey("X-Client-Session-Id")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyWithoutMarkerReturnsTheSameContext(CancellationToken ct)
    {
        var context = new CopilotRequestContext { InteractionType = "conversation-user" };
        CopilotRequestContext applied = SubagentMarker.Apply(context, null);
        await Assert.That(applied).IsEqualTo(context);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task JsNumberFormatsLikeString(CancellationToken ct)
    {
        await Assert.That(SubagentMarkerValue.JsNumber(7)).IsEqualTo("7");
        await Assert.That(SubagentMarkerValue.JsNumber(0)).IsEqualTo("0");
        await Assert.That(SubagentMarkerValue.JsNumber(-0.0)).IsEqualTo("0");
        await Assert.That(SubagentMarkerValue.JsNumber(1.5)).IsEqualTo("1.5");
        await Assert.That(SubagentMarkerValue.JsNumber(1e21)).IsEqualTo("1e+21");
        await Assert.That(SubagentMarkerValue.JsNumber(double.PositiveInfinity)).IsEqualTo("Infinity");
        await Assert.That(SubagentMarkerValue.JsNumber(double.NaN)).IsEqualTo("NaN");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerValueTruthinessMatchesJavaScript(CancellationToken ct)
    {
        using JsonDocument document = JsonDocument.Parse("""[null,true,false,0,1,"","x",[],[1],{},{"a":1}]""");
        var values = document.RootElement.EnumerateArray().Select(SubagentMarkerValue.FromElement).ToList();
        await Assert.That(values[0].IsPresent).IsFalse();
        await Assert.That(values[1].IsTruthy).IsTrue();
        await Assert.That(values[2].IsTruthy).IsFalse();
        await Assert.That(values[3].IsTruthy).IsFalse();
        await Assert.That(values[4].IsTruthy).IsTrue();
        await Assert.That(values[5].IsTruthy).IsFalse();
        await Assert.That(values[6].IsTruthy).IsTrue();
        await Assert.That(values[7].IsTruthy).IsTrue();
        await Assert.That(values[7].Text).IsEqualTo(string.Empty);
        await Assert.That(values[8].Text).IsEqualTo("1");
        await Assert.That(values[9].Text).IsEqualTo("[object Object]");
        await Assert.That(values[10].Text).IsEqualTo("[object Object]");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
