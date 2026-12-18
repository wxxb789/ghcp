using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.CopilotRequestHeaders;

/// <summary>
/// Client-supplied interaction headers. Null means absent; an empty string is a header sent with an
/// empty value, which suppresses JS `??` fallbacks and is not forwarded.
/// </summary>
public sealed record CopilotRequestContext
{
    public string? InteractionType { get; init; }

    public string? AgentTaskId { get; init; }

    public string? ParentAgentTaskId { get; init; }

    public string? ClientSessionId { get; init; }

    public string? InteractionId { get; init; }

    public string? ClientMachineId { get; init; }

    public static CopilotRequestContext Read(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        return new CopilotRequestContext
        {
            InteractionType = ReadHeader(headers, "x-interaction-type"),
            AgentTaskId = ReadHeader(headers, "x-agent-task-id"),
            ParentAgentTaskId = ReadHeader(headers, "x-parent-agent-id"),
            ClientSessionId = ReadHeader(headers, "x-client-session-id") ?? ReadHeader(headers, "x-session-id"),
            InteractionId = ReadHeader(headers, "x-interaction-id"),
            ClientMachineId = ReadHeader(headers, "x-client-machine-id"),
        };
    }

    private static string? ReadHeader(IHeaderDictionary headers, string name)
    {
        if (!headers.TryGetValue(name, out StringValues values))
        {
            return null;
        }

        return values.Count == 0 ? string.Empty : values.ToString();
    }
}
