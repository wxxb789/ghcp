using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

public sealed class SubagentMarkerPayload
{
    private SubagentMarkerPayload(SubagentMarkerValue agentId, SubagentMarkerValue sessionId, SubagentMarkerValue agentType)
    {
        AgentId = agentId;
        SessionId = sessionId;
        AgentType = agentType;
    }

    public SubagentMarkerValue AgentId { get; }

    public SubagentMarkerValue SessionId { get; }

    public SubagentMarkerValue AgentType { get; }

    internal static SubagentMarkerPayload FromObject(JsonElement marker) =>
        new(
            SubagentMarkerValue.FromProperty(marker, "agent_id"),
            SubagentMarkerValue.FromProperty(marker, "session_id"),
            SubagentMarkerValue.FromProperty(marker, "agent_type"));
}
