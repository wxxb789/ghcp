using System.Text;
using Ghcp.Kernel.JsonRewrite;
using Microsoft.AspNetCore.Builder;

namespace Ghcp.HostTests;

/// <summary>
/// Goal 0025 C8a, the A-to-A rule (design.md D26): a successful Messages passthrough request builds no
/// full-document tree and no IR. Streaming exchanges are observed end to end; a non-stream one still parses
/// its response once, which Goal 0025 C8d1 removes.
/// </summary>
public sealed class MessagesPassthroughNoTreeTests
{
    // No op changes anything: the resolved model is the requested one and no field needs a patch.
    private const string Unpatched =
        """{"model":"claude-opus-5.5","max_tokens":64,"stream":true,"messages":[{"role":"user","content":"hi"}]}""";

    // A marker, a placeholder thinking block, a legacy field and cache_control extra keys all patch.
    private const string Patched =
        """{"model":"claude-opus-5.5","max_tokens":64,"stream":true,"citations":[],"output_format":null,"system":[{"type":"text","text":"__SUBAGENT_MARKER__{\"session_id\":\"s\",\"agent_id\":\"a\",\"agent_type\":\"t\"}"},{"type":"text","text":"s","cache_control":{"type":"ephemeral","ttl":"1h"}}],"messages":[{"role":"user","content":"hi"},{"role":"assistant","content":[{"type":"thinking","thinking":"Thinking...","signature":"s"},{"type":"text","text":"t"}]},{"role":"user","content":"go"}]}""";

    [Test, Timeout(10_000)]
    [Arguments(Unpatched, false)]
    [Arguments(Unpatched, true)]
    [Arguments(Patched, false)]
    [Arguments(Patched, true)]
    public async Task SuccessfulPassthroughBuildsNoDocumentTreeAndNoIr(string request, bool guard, CancellationToken ct)
    {
        JsonParseTally tally = await RunAsync(request, guard, ct);

        await Assert.That(tally.FullDocuments).IsEqualTo(0);
        await Assert.That(tally.IrDecodes).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task NonStreamPassthroughParsesOnlyItsResponse(CancellationToken ct)
    {
        JsonParseTally tally = await RunAsync(Unpatched.Replace("true", "false", StringComparison.Ordinal), guard: false, ct);

        await Assert.That(tally.FullDocuments).IsEqualTo(1);
        await Assert.That(tally.IrDecodes).IsEqualTo(0);
    }

    /// <summary>The control: the same observer sees a translated request's tree-free decode and an error's tree.</summary>
    [Test, Timeout(10_000)]
    public async Task TheObserverCountsTreesAndIrWhereTheyAreBuilt(CancellationToken ct)
    {
        JsonParseTally translated = await RunAsync(
            Unpatched.Replace("claude-opus-5.5", "gpt-5.6", StringComparison.Ordinal), guard: false, ct);
        JsonParseTally invalid = await RunAsync("""{"model":"m"}""", guard: false, ct, expectedStatus: 400);

        await Assert.That(translated.IrDecodes).IsGreaterThan(0);
        await Assert.That(invalid.FullDocuments).IsGreaterThan(0);
        await Assert.That(invalid.Nodes).IsGreaterThan(0);
    }

    private static async Task<JsonParseTally> RunAsync(
        string request,
        bool guard,
        CancellationToken ct,
        int expectedStatus = 200)
    {
        JsonParseTally? tally = null;
        await using TestApp app = await HostFixture.StartAsync(
            rateLimitSeconds: guard ? 1 : 0,
            configureApp: web => web.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/v1/messages", StringComparison.Ordinal))
                {
                    tally = JsonParseObserver.Observe();
                }

                await next(context);
            }));
        using HttpResponseMessage response = await HostFixture.PostChatAsync(
            app.Client, "/v1/messages", Encoding.UTF8.GetBytes(request));
        _ = await response.Content.ReadAsByteArrayAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(expectedStatus);
        return tally!;
    }
}
