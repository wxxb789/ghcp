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

    private static void AddIfNonEmpty(Dictionary<string, string> headers, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            headers[name] = value;
        }
    }
}
