using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.AnthropicMessagesProtocol;

public sealed class AnthropicMessagesAdapter : IInboundConversationAdapter
{
    public ClientProtocol Protocol => ClientProtocol.AnthropicMessages;

    public AnthropicMessagesValidationResult Validate(
        ReadOnlyMemory<byte> body,
        string? contentType,
        bool acceptToolReference = false) =>
        AnthropicMessagesRequestValidator.Validate(body, contentType, acceptToolReference);

    public ConversationRequest Decode(
        RequestBufferLease lease,
        AnthropicMessagesRequestFacts facts,
        string resolvedModel,
        CopilotRequestContext context) =>
        AnthropicMessagesRequestDecoder.Decode(lease, facts, resolvedModel, context);

    /// <summary>Map a wire-level IR feature rejection to the Anthropic error dialect of that wire.</summary>
    public ProxyError MapTranslationFailure(ConversationTranslationException failure, UpstreamWire wire)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure.Feature switch
        {
            ConversationUnsupportedFeature.OutputFormat => SemanticFieldList.OutputFormatError,
            ConversationUnsupportedFeature.ServiceTier => Reject(
                AnthropicRequestField.ServiceTier,
                wire == UpstreamWire.CopilotResponses
                    ? "Anthropic service_tier is not supported on the Responses execution path."
                    : "Anthropic service_tier cannot be translated to Chat Completions."),
            ConversationUnsupportedFeature.BuiltinTool => Reject(
                AnthropicRequestField.BuiltinTool,
                $"Anthropic built-in/toolset \"{failure.Detail}\" cannot be translated to "
                + (wire == UpstreamWire.CopilotResponses ? "the Responses API." : "Chat Completions.")),
            ConversationUnsupportedFeature.InlineToolDefinition => Reject(
                AnthropicRequestField.InlineToolDefinition,
                "A mid-conversation tool definition cannot be translated; declare the tool in `tools` instead."),
            ConversationUnsupportedFeature.StopSequences => new ProxyError(
                ProxyErrorKind.TranslationFailure,
                400,
                "Anthropic stop_sequences cannot be forwarded through the Responses execution path.",
                Code: "unsupported_stop_sequences"),
            _ => throw new ArgumentOutOfRangeException(nameof(failure), failure.Feature, "Unexpected unsupported IR feature."),
        };
    }

    private static ProxyError Reject(AnthropicRequestField field, string message) =>
        new(ProxyErrorKind.TranslationFailure, 400, message, Code: SemanticFieldList.Fields[field].Code);
}
