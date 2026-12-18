using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotRequestHeaders;

/// <summary>
/// Applies ghc-proxy `withSubagentMarker` semantics with JavaScript `??`: a header that is present
/// (even empty) never falls back, and a present-but-falsy marker value is chosen and then not sent.
/// </summary>
public static class SubagentMarker
{
    public static CopilotRequestContext Apply(CopilotRequestContext context, SubagentMarkerPayload? marker)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (marker is null)
        {
            return context;
        }

        string? interactionType = string.IsNullOrEmpty(context.InteractionType)
            || string.Equals(context.InteractionType, "conversation-user", StringComparison.Ordinal)
            ? "conversation-subagent"
            : context.InteractionType;

        return context with
        {
            InteractionType = interactionType,
            AgentTaskId = context.AgentTaskId
                ?? ToHeaderValue(marker.AgentId)
                ?? ToHeaderValue(marker.SessionId),
            ClientSessionId = context.ClientSessionId ?? ToHeaderValue(marker.SessionId),
        };
    }

    private static string? ToHeaderValue(SubagentMarkerValue value)
    {
        if (!value.IsPresent)
        {
            return null;
        }

        return value.IsTruthy ? value.Text ?? string.Empty : string.Empty;
    }
}
