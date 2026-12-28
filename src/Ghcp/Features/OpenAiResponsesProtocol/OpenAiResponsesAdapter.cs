using System.Buffers;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>
/// The Responses client's inbound entry point. The `/responses` routes validate through it; the
/// IR decoder and the response/stream encoders are Goal 0010a's; the target-aware Chat/Messages
/// client path (Chat client decoder and Messages wire codecs) lands in Goal 0010b.
/// </summary>
public sealed class OpenAiResponsesAdapter : IInboundConversationAdapter
{
    public ClientProtocol Protocol => ClientProtocol.OpenAiResponses;

    public OpenAiResponsesValidationResult Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        bool useFunctionApplyPatch,
        bool inputTokensMode = false) =>
        OpenAiResponsesRequestValidator.Validate(body, contentType, useFunctionApplyPatch, inputTokensMode);

    public OpenAiResponsesValidationResult ValidateSchema(
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed,
        bool useFunctionApplyPatch,
        bool inputTokensMode = false) =>
        OpenAiResponsesRequestValidator.ValidateSchema(body, contentType, parsed, useFunctionApplyPatch, inputTokensMode);

    /// <summary>Rescans an emulator-expanded body without re-validating it.</summary>
    public OpenAiResponsesRequestFacts Rescan(ReadOnlyMemory<byte> body, bool useFunctionApplyPatch)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);
        if (!parsed.Success || parsed.Root is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            throw new InvalidOperationException("the emulator-expanded body is not a JSON object");
        }

        return OpenAiResponsesRequestScanner.Scan(body, root, hadBom: false, inputTokensMode: false, useFunctionApplyPatch);
    }

    public OpenAiResponsesBridgeDecoded Decode(
        RequestBufferLease lease,
        OpenAiResponsesRequestFacts facts,
        ModelProfile profile,
        string resolvedModel,
        CopilotRequestContext clientContext,
        bool useFunctionApplyPatch,
        string? effectiveEffort = null,
        OpenAiResponsesTranslationTarget target = OpenAiResponsesTranslationTarget.Chat) =>
        OpenAiResponsesRequestDecoder.Decode(
            lease,
            facts,
            profile,
            resolvedModel,
            clientContext,
            useFunctionApplyPatch,
            effectiveEffort,
            target);

    public byte[] EncodeResponse(
        ConversationResponse response,
        OpenAiResponsesBridgeContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null,
        ResponsesResponseDecoration? decoration = null,
        Action<byte[]>? onTerminalResponse = null) =>
        OpenAiResponsesResponseEncoder.Encode(response, context, modelOverride, timeProvider, decoration, onTerminalResponse);

    public OpenAiResponsesStreamEncoder CreateStreamEncoder(
        IBufferWriter<byte> output,
        OpenAiResponsesBridgeContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null,
        ResponsesResponseDecoration? decoration = null,
        Action<byte[]>? onTerminalResponse = null) =>
        new(output, context, modelOverride, timeProvider, decoration, onTerminalResponse);
}
