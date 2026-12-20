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

    /// <summary>Map a wire-level IR feature rejection to the Anthropic error dialect.</summary>
    public ProxyError MapTranslationFailure(ConversationTranslationException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure.Feature switch
        {
            ConversationUnsupportedFeature.OutputFormat => SemanticFieldList.OutputFormatError,
            ConversationUnsupportedFeature.ServiceTier => Reject(
                AnthropicRequestField.ServiceTier,
                "Anthropic service_tier cannot be translated to Chat Completions."),
            ConversationUnsupportedFeature.BuiltinTool => Reject(
                AnthropicRequestField.BuiltinTool,
                $"Anthropic built-in/toolset \"{failure.Detail}\" cannot be translated to Chat Completions."),
            ConversationUnsupportedFeature.InlineToolDefinition => Reject(
                AnthropicRequestField.InlineToolDefinition,
                "A mid-conversation tool definition cannot be translated; declare the tool in `tools` instead."),
            _ => throw new ArgumentOutOfRangeException(nameof(failure), failure.Feature, "Unexpected unsupported IR feature."),
        };
    }

    private static ProxyError Reject(AnthropicRequestField field, string message) =>
        new(ProxyErrorKind.TranslationFailure, 400, message, Code: SemanticFieldList.Fields[field].Code);
}
