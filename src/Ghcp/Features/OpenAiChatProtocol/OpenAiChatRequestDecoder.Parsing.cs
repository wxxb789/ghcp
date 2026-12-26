using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.OpenAiChatProtocol;

public static partial class OpenAiChatRequestDecoder
{
    private static void ApplyTargetRejections(
        ConversationRequest request,
        UpstreamWire targetWire,
        List<string> effects,
        List<(int Message, int Content, string Url)> remoteImages,
        bool invalidToolArguments)
    {
        if (targetWire == UpstreamWire.CopilotResponses)
        {
            if (request.Generation.StopSequences is { Length: > 0 })
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.TranslationFailure,
                    400,
                    StopMessage,
                    Code: "unsupported_stop_sequences"));
            }

            if (remoteImages.Count > 0)
            {
                (int message, int content, _) = remoteImages[0];
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.InvalidRequest,
                    400,
                    RemoteImageMessage,
                    Param: $"messages[{message}].content[{content}].image_url",
                    Code: "unsupported_input_image_remote_url"));
            }
        }
        else if (targetWire == UpstreamWire.CopilotMessages)
        {
            if (remoteImages.Count > 0)
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.TranslationFailure,
                    400,
                    "Chat remote image URLs cannot be forwarded through the Messages execution path.",
                    Code: "unsupported_input_image"));
            }

            if (invalidToolArguments)
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.TranslationFailure,
                    400,
                    "Chat tool call arguments must be a JSON object string.",
                    Code: "unsupported_tool_arguments"));
            }
        }

        _ = effects;
    }

    private static (ConversationJson Json, bool ValidObject) ParseArguments(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return (default, false);
        }

        try
        {
            JsonRewriteParseResult parsed = JsonRewriteParser.Parse(
                Encoding.UTF8.GetBytes(arguments),
                rejectDuplicateKeys: false);
            if (parsed.Success && parsed.Root is { Kind: JsonRewriteNodeKind.ObjectValue } root)
            {
                return (ConversationJson.FromOwned(root.RawSpan().ToArray()), true);
            }
        }
        catch (JsonException)
        {
        }

        return (default, false);
    }

    private static (string? SafetyIdentifier, string? PromptCacheKey) ParseUserId(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return (null, null);
        }

        return (ParseAccountId(userId), ParseSessionId(userId));
    }

    private static string? ParseAccountId(string userId)
    {
        int start = userId.IndexOf("user_", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int valueStart = start + "user_".Length;
        int valueEnd = userId.IndexOf('_', valueStart);
        if (valueEnd <= valueStart
            || !userId.AsSpan(valueEnd).StartsWith("_account", StringComparison.Ordinal))
        {
            return null;
        }

        return userId[valueStart..valueEnd];
    }

    private static string? ParseSessionId(string userId)
    {
        int start = userId.IndexOf("_session_", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int valueStart = start + "_session_".Length;
        return userId.Length > valueStart ? userId[valueStart..] : null;
    }

    private static bool TryParseDataUrl(string url, out string mediaType, out string data)
    {
        mediaType = string.Empty;
        data = string.Empty;
        if (!url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int comma = url.IndexOf(',');
        if (comma <= "data:".Length)
        {
            return false;
        }

        string meta = url["data:".Length..comma];
        const string suffix = ";base64";
        if (!meta.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        mediaType = meta[..^suffix.Length];
        if (mediaType.Length == 0)
        {
            return false;
        }

        data = url[(comma + 1)..];
        return true;
    }

    private static ConversationClientContext BuildClientContext(CopilotRequestContext context, OpenAiChatRequestFacts facts)
    {
        CopilotRequestContext normalized = SubagentMarker.Apply(context, facts.Marker);
        return new ConversationClientContext
        {
            InteractionType = normalized.InteractionType,
            InteractionId = normalized.InteractionId,
            AgentTaskId = normalized.AgentTaskId,
            ParentAgentTaskId = normalized.ParentAgentTaskId,
            ClientSessionId = normalized.ClientSessionId,
            ClientMachineId = normalized.ClientMachineId,
            IsSubagent = facts.HasMarker,
        };
    }
}
