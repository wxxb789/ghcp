using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class MessagesSubagentMarkerTests
{
    private const string Marker = """__SUBAGENT_MARKER__{"agent_id":"agent-1","session_id":"sess-1"}""";

    private const string MarkerJson = """__SUBAGENT_MARKER__{\"agent_id\":\"agent-1\",\"session_id\":\"sess-1\"}""";

    private const string CatalogJson = """
        {"data":[{"id":"claude-opus-5.5","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"structured_outputs":true},"limits":{}}}]}
        """;

    [Test, Timeout(10_000)]
    public async Task SentenceMarkerJoinsWithNewline(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"before {{MarkerJson}} after"}]}""");
        await Assert.That(FirstContent(probe)).IsEqualTo("before\nafter");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TrailingWhitespaceAroundMarkerIsTrimmed(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"before \u00A0\t{{MarkerJson}} \t"}]}""");
        await Assert.That(FirstContent(probe)).IsEqualTo("before");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerOnlySystemStringIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"system":"{{MarkerJson}}","messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        await Assert.That(body.RootElement.TryGetProperty("system", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerOnlySystemTextBlockIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"system":[{"type":"text","text":"keep"},{"type":"text","text":"{{MarkerJson}}"}],"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        JsonElement system = body.RootElement.GetProperty("system");
        await Assert.That(system.GetArrayLength()).IsEqualTo(1);
        await Assert.That(system[0].GetProperty("text").GetString()).IsEqualTo("keep");
    }

    [Test, Timeout(10_000)]
    public async Task MarkerOnlyContentTextBlockIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":[{"type":"text","text":"keep"},{"type":"text","text":"{{MarkerJson}}"}]}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        JsonElement content = body.RootElement.GetProperty("messages")[0].GetProperty("content");
        await Assert.That(content.GetArrayLength()).IsEqualTo(1);
        await Assert.That(content[0].GetProperty("text").GetString()).IsEqualTo("keep");
    }

    [Test, Timeout(10_000)]
    public async Task MarkerOnlyUserMessageIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"hi"},{"role":"user","content":" {{MarkerJson}} "}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        await Assert.That(body.RootElement.GetProperty("messages").GetArrayLength()).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptiedAssistantStringMessageIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"hi"},{"role":"assistant","content":""}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        await Assert.That(body.RootElement.GetProperty("messages").GetArrayLength()).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptiedUserArrayMessageIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"hi"},{"role":"user","content":[]}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        await Assert.That(body.RootElement.GetProperty("messages").GetArrayLength()).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptiedSystemRoleMessagesAreRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"system","content":""},{"role":"system","content":[]},{"role":"system","content":[{"type":"text","text":""}]},{"role":"system","content":[{"type":"text","text":"keep"}]},{"role":"user","content":"ok"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        JsonElement messages = body.RootElement.GetProperty("messages");
        await Assert.That(messages.GetArrayLength()).IsEqualTo(2);
        await Assert.That(messages[0].GetProperty("role").GetString()).IsEqualTo("system");
        await Assert.That(messages[0].GetProperty("content")[0].GetProperty("text").GetString()).IsEqualTo("keep");
        await Assert.That(messages[1].GetProperty("role").GetString()).IsEqualTo("user");
    }

    [Test, Timeout(10_000)]
    public async Task EmptyTextPartMessageIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"hi"},{"role":"user","content":[{"type":"text","text":""}]}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        await Assert.That(body.RootElement.GetProperty("messages").GetArrayLength()).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptySystemArrayIsRemoved(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync("""{"model":"claude-opus-5.5","max_tokens":100,"system":[],"messages":[{"role":"user","content":"hi"}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        await Assert.That(body.RootElement.TryGetProperty("system", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerPayloadSetsSubagentHeaders(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"hi {{MarkerJson}}"}]}""");
        await Assert.That(probe.Headers["X-Initiator"]).IsEqualTo("agent");
        await Assert.That(probe.Headers["X-Interaction-Type"]).IsEqualTo("conversation-subagent");
        await Assert.That(probe.Headers["X-Agent-Task-Id"]).IsEqualTo("agent-1");
        await Assert.That(probe.Headers["X-Client-Session-Id"]).IsEqualTo("sess-1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MalformedMarkerIsLeftIntact(CancellationToken ct)
    {
        const string text = "before __SUBAGENT_MARKER__{not json after";
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"{{text}}"}]}""");
        await Assert.That(FirstContent(probe)).IsEqualTo(text);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SystemReminderWrappingMarkerIsStripped(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":"before <system-reminder>{{MarkerJson}} note</system-reminder> after"}]}""");
        await Assert.That(FirstContent(probe)).IsEqualTo("before\nafter");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MarkerInsideToolResultIsNotRewritten(CancellationToken ct)
    {
        MarkerProbe probe = await RunAsync($$"""{"model":"claude-opus-5.5","max_tokens":100,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":[{"type":"text","text":"{{MarkerJson}}"}]}]}]}""");
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        JsonElement block = body.RootElement.GetProperty("messages")[0].GetProperty("content")[0];
        string inner = block.GetProperty("content")[0].GetProperty("text").GetString()!;
        await Assert.That(inner).IsEqualTo(Marker);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed record MarkerProbe(string Body, IReadOnlyDictionary<string, string> Headers);

    private static string FirstContent(MarkerProbe probe)
    {
        using JsonDocument body = JsonDocument.Parse(probe.Body);
        return body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
    }

    private static async Task<MarkerProbe> RunAsync(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(body, "application/json");
        await Assert.That(validation.Error).IsNull().Because(json);
        AnthropicMessagesRequestFacts facts = validation.Facts!;
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(CatalogJson, Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion), new CatalogBearerSource());
        await catalog.InitializeAsync(CancellationToken.None);
        var resolver = new ModelResolver(CodecRuntimeFixture.Accessor(catalog));
        ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Messages);
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(
            facts,
            resolution,
            new ModelProfile(resolution.Model),
            new CopilotRequestContext(),
            anthropicBetaHeader: null);
        using var buffer = new JsonRewriteBuffer(body.Length + 64);
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(body, plan.RequestOps, facts.GenericFacts, headers: null, buffer);
        return new MarkerProbe(Encoding.UTF8.GetString(rewritten.Body.Span), plan.Headers);
    }
}
