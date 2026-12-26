using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>
/// The Responses client's inbound entry point. The `/responses` routes validate through it; the
/// IR decoder and the response/stream encoders are Goal 0010a's; the Chat client decoder is 0010b's.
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
}
