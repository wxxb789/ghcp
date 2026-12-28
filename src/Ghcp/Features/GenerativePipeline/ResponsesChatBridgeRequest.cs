using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.GenerativePipeline;

/// <summary>
/// The handler-ordered Responses -> Chat bridge request path: emulator-absent store rule, effort clamp,
/// bridge policy/decode, then the IR-driven Chat encoder.
/// </summary>
public static class ResponsesChatBridgeRequest
{
    public const string StoreMessage =
        "store defaults to true and requires the local Responses emulator; set store=false for stateless Chat translation.";

    public static ResponsesChatBridgeEncoded Encode(
        OpenAiResponsesAdapter adapter,
        RequestBufferLease lease,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        ModelResolutionResult resolution,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch, bool emulatorPrepared = false)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(clientContext);

        if (!emulatorPrepared && facts.Root.FindProperty("store") is not { Kind: JsonRewriteNodeKind.False })
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                StoreMessage,
                Param: "store",
                Code: "unsupported_responses_state"));
        }

        var effects = new List<string>();
        string? effort = facts.ReasoningEffort;
        if (!string.IsNullOrEmpty(effort)
            && CopilotResponsesPatchPlan.ClampEffort(effort, profile, out string? clamped)
            && clamped is not null)
        {
            effort = clamped;
            effects.Add("responses.reasoning_effort_lowered");
        }

        OpenAiResponsesBridgeDecoded decoded = adapter.Decode(
            lease,
            facts,
            profile,
            resolution.ResolvedModel,
            clientContext,
            useFunctionApplyPatch,
            effort);
        CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(decoded.Request);
        effects.AddRange(decoded.Effects);
        effects.AddRange(encoded.Effects);
        return new ResponsesChatBridgeEncoded(encoded, decoded.Request, decoded.Context, effects);
    }

    public static ResponsesChatBridgeEncoded Encode(
        RequestBufferLease lease,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        ModelResolutionResult resolution,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch, bool emulatorPrepared = false) =>
        Encode(
            new OpenAiResponsesAdapter(),
            lease,
            facts,
            profile,
            resolution,
            clientContext,
            useFunctionApplyPatch,
            emulatorPrepared);
}
