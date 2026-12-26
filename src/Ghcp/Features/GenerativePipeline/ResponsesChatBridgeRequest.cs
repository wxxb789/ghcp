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

/// <summary>The encoded bridge request, its response context and the counted effects.</summary>
public sealed class ResponsesChatBridgeEncoded(
    CopilotChatEncodedRequest encoded,
    ConversationRequest request,
    OpenAiResponsesBridgeContext context,
    IReadOnlyList<string> effects)
{
    public CopilotChatEncodedRequest Encoded { get; } = encoded;

    public ConversationRequest Request { get; } = request;

    public OpenAiResponsesBridgeContext Context { get; } = context;

    public IReadOnlyList<string> Effects { get; } = effects;
}

/// <summary>
/// The handler-ordered Responses -> Chat bridge request path: emulator-absent store rule, effort clamp,
/// bridge policy/decode, then the IR-driven Chat encoder.
/// </summary>
public static class ResponsesChatBridgeRequest
{
    public const string StoreMessage =
        "store defaults to true and requires the local Responses emulator; set store=false for stateless Chat translation.";

    public static ResponsesChatBridgeEncoded Encode(
        RequestBufferLease lease,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        ModelResolutionResult resolution,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(clientContext);

        if (facts.Root.FindProperty("store") is not { Kind: JsonRewriteNodeKind.False })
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

        OpenAiResponsesBridgeDecoded decoded = OpenAiResponsesRequestDecoder.Decode(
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
}
