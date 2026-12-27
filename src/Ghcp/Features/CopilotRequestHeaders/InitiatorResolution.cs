using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotRequestHeaders;

/// <summary>Resolves `X-Initiator` and the Chat-wire defaulted interaction headers.</summary>
public static class InitiatorResolution
{
    public static string ResolveInitiator(bool hasAssistantOrToolTurn, string? interactionType)
    {
        return interactionType switch
        {
            "conversation-agent" or "conversation-subagent" or "conversation-background" => "agent",
            "conversation-user" => "user",
            _ => hasAssistantOrToolTurn ? "agent" : "user",
        };
    }

    public static Dictionary<string, string> BuildChatHeaders(
        CopilotRequestContext context,
        bool hasAssistantOrToolTurn,
        bool hasImage)
    {
        ArgumentNullException.ThrowIfNull(context);

        string initiator = ResolveInitiator(hasAssistantOrToolTurn, context.InteractionType);
        string? interactionType = context.InteractionType
            ?? (initiator == "agent" ? "conversation-agent" : "conversation-user");
        string? interactionId = context.InteractionId ?? Guid.NewGuid().ToString();

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Initiator"] = initiator,
        };

        AddIfNonEmpty(headers, "X-Interaction-Type", interactionType);
        AddIfNonEmpty(headers, "X-Agent-Task-Id", context.AgentTaskId);
        AddIfNonEmpty(headers, "X-Parent-Agent-Id", context.ParentAgentTaskId);
        AddIfNonEmpty(headers, "X-Client-Session-Id", context.ClientSessionId);
        AddIfNonEmpty(headers, "X-Interaction-Id", interactionId);
        AddIfNonEmpty(headers, "X-Client-Machine-Id", context.ClientMachineId);
        if (hasImage)
        {
            headers["copilot-vision-request"] = "true";
        }

        return headers;
    }

    public static Dictionary<string, string> BuildMessagesHeaders(
        CopilotRequestContext context,
        string? anthropicBetaHeader)
    {
        ArgumentNullException.ThrowIfNull(context);

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Initiator"] = "agent",
        };

        AddIfNonEmpty(headers, "X-Interaction-Type", context.InteractionType);
        AddIfNonEmpty(headers, "X-Agent-Task-Id", context.AgentTaskId);
        AddIfNonEmpty(headers, "X-Parent-Agent-Id", context.ParentAgentTaskId);
        AddIfNonEmpty(headers, "X-Client-Session-Id", context.ClientSessionId);
        AddIfNonEmpty(headers, "X-Interaction-Id", context.InteractionId);
        AddIfNonEmpty(headers, "X-Client-Machine-Id", context.ClientMachineId);

        if (ProcessAnthropicBetaHeader(anthropicBetaHeader) is { } beta)
        {
            headers["anthropic-beta"] = beta;
        }

        return headers;
    }

    public static Dictionary<string, string> BuildMessagesHeaders(
        ConversationClientContext context,
        string? anthropicBetaHeader)
    {
        ArgumentNullException.ThrowIfNull(context);
        return BuildMessagesHeaders(
            new CopilotRequestContext
            {
                InteractionType = context.InteractionType,
                InteractionId = context.InteractionId,
                AgentTaskId = context.AgentTaskId,
                ParentAgentTaskId = context.ParentAgentTaskId,
                ClientSessionId = context.ClientSessionId,
                ClientMachineId = context.ClientMachineId,
            },
            anthropicBetaHeader);
    }

    public static Dictionary<string, string> BuildResponsesHeaders(
        CopilotRequestContext context,
        bool hasAgentInitiator,
        bool hasVision)
    {
        ArgumentNullException.ThrowIfNull(context);

        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Initiator"] = ResolveInitiator(hasAgentInitiator, context.InteractionType),
        };

        AddContextHeaders(headers, context);
        if (hasVision)
        {
            headers["copilot-vision-request"] = "true";
        }

        return headers;
    }

    public static Dictionary<string, string> BuildResponsesContextHeaders(CopilotRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        AddContextHeaders(headers, context);
        return headers;
    }

    private static void AddContextHeaders(Dictionary<string, string> headers, CopilotRequestContext context)
    {
        AddIfNonEmpty(headers, "X-Interaction-Type", context.InteractionType);
        AddIfNonEmpty(headers, "X-Agent-Task-Id", context.AgentTaskId);
        AddIfNonEmpty(headers, "X-Parent-Agent-Id", context.ParentAgentTaskId);
        AddIfNonEmpty(headers, "X-Client-Session-Id", context.ClientSessionId);
        AddIfNonEmpty(headers, "X-Interaction-Id", context.InteractionId);
        AddIfNonEmpty(headers, "X-Client-Machine-Id", context.ClientMachineId);
    }

    public static string? ProcessAnthropicBetaHeader(string? rawHeader)
    {
        if (string.IsNullOrEmpty(rawHeader))
        {
            return null;
        }

        var filtered = new List<string>();
        foreach (string rawValue in rawHeader.Split(','))
        {
            string value = SubagentMarkerText.TrimEndJs(SubagentMarkerText.TrimStartJs(rawValue));
            if (value.Length == 0
                || IsContextBeta(value)
                || IsMidConversationSystemBeta(value))
            {
                continue;
            }

            filtered.Add(value);
        }

        return filtered.Count > 0 ? string.Join(',', filtered) : null;
    }

    private static bool IsContextBeta(string value)
    {
        const string prefix = "context-";
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Length <= prefix.Length + 2)
        {
            return false;
        }

        int index = prefix.Length;
        int digits = 0;
        while (index < value.Length && value[index] is >= '0' and <= '9')
        {
            index++;
            digits++;
        }

        return digits > 0
            && index + 1 < value.Length
            && value[index] is 'k' or 'm'
            && value[index + 1] == '-';
    }

    private static bool IsMidConversationSystemBeta(string value)
    {
        const string prefix = "mid-conversation-system-";
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Length != prefix.Length + 10)
        {
            return false;
        }

        ReadOnlySpan<char> date = value.AsSpan(prefix.Length);
        return date[4] == '-' && date[7] == '-'
            && char.IsAsciiDigit(date[0]) && char.IsAsciiDigit(date[1]) && char.IsAsciiDigit(date[2]) && char.IsAsciiDigit(date[3])
            && char.IsAsciiDigit(date[5]) && char.IsAsciiDigit(date[6])
            && char.IsAsciiDigit(date[8]) && char.IsAsciiDigit(date[9]);
    }

    private static void AddIfNonEmpty(Dictionary<string, string> headers, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            headers[name] = value;
        }
    }
}
