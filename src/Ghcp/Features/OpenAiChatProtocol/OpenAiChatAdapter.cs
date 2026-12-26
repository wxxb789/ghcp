using System.Buffers;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed class OpenAiChatAdapter : IInboundConversationAdapter
{
    public ClientProtocol Protocol => ClientProtocol.OpenAiChat;

    public OpenAiChatValidationResult Validate(ReadOnlyMemory<byte> body, string? contentType) =>
        OpenAiChatRequestValidator.Validate(body, contentType);

    public OpenAiChatDecoded Decode(
        RequestBufferLease lease,
        OpenAiChatRequestFacts facts,
        ModelProfile profile,
        string resolvedModel,
        CopilotRequestContext clientContext,
        UpstreamWire targetWire) =>
        OpenAiChatRequestDecoder.Decode(lease, facts, profile, resolvedModel, clientContext, targetWire);

    public byte[] EncodeResponse(
        ConversationResponse response,
        OpenAiChatResponseContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null) =>
        OpenAiChatResponseEncoder.Encode(response, context, modelOverride, timeProvider);

    public OpenAiChatStreamEncoder CreateStreamEncoder(
        IBufferWriter<byte> output,
        OpenAiChatResponseContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null) =>
        new(output, context, modelOverride, timeProvider);

    /// <summary>Map a wire-level IR feature rejection to the OpenAI Chat error dialect for the target wire.</summary>
    public ProxyError MapTranslationFailure(ConversationTranslationException failure, UpstreamWire wire)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure.Feature switch
        {
            ConversationUnsupportedFeature.StopSequences => Reject(
                "Chat stop cannot be forwarded through the Responses execution path.",
                "unsupported_stop_sequences"),
            ConversationUnsupportedFeature.ToolStrict => Reject(
                "Chat function tools with strict:true cannot be forwarded through the Messages execution path.",
                "unsupported_tool_strict"),
            ConversationUnsupportedFeature.ReasoningEffort => Reject(
                "Chat reasoning_effort values minimal and none cannot be forwarded through the Messages execution path.",
                "unsupported_reasoning_effort"),
            ConversationUnsupportedFeature.StructuredOutput => Reject(
                "Chat response_format cannot be represented on the Messages execution path.",
                "unsupported_structured_output"),
            ConversationUnsupportedFeature.MaxOutputTokens => Reject(
                "Chat request has no max_completion_tokens and the model advertises no max_output_tokens.",
                "unsupported_max_tokens"),
            ConversationUnsupportedFeature.InputImage => Reject(
                "Chat image input must be a base64 data URL for the Messages execution path.",
                "unsupported_input_image"),
            ConversationUnsupportedFeature.InputContent => Reject(
                "Chat system and developer content must be text for the Messages execution path.",
                "unsupported_input_content"),
            _ => throw new ArgumentOutOfRangeException(nameof(failure), failure.Feature, "Unexpected unsupported IR feature."),
        };
    }

    private static ProxyError Reject(string message, string code) =>
        new(ProxyErrorKind.TranslationFailure, 400, message, Code: code);
}
