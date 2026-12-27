using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The facts the encoded Messages -&gt; Responses body carries into <see cref="CopilotResponsesPatchPlan.BuildTranslated"/>:
/// the subsets of <c>OpenAiResponsesRequestFacts</c> that the request ops and headers read.
/// Presence means the key exists, because the encoder always writes <c>temperature</c> and
/// <c>top_p</c> (null when the client sent neither) and the reference filters on key presence.
/// </summary>
public sealed record CopilotResponsesTranslatedFacts
{
    private static readonly IReadOnlySet<string> EmptyKeys = new HashSet<string>(StringComparer.Ordinal);

    public int PhaseCount { get; init; }

    public int PhaseCountAfterCompaction { get; init; }

    public string Model { get; init; } = string.Empty;

    public IReadOnlySet<string> RootKeys { get; init; } = EmptyKeys;

    public RequestFacts CompactionFacts { get; init; } = new();

    public int CompactionRemovedCount { get; init; }

    public double? MaxOutputTokens { get; init; }

    public bool StreamNull { get; init; }

    public bool StreamTrue { get; init; }

    public bool TemperaturePresent { get; init; }

    public bool TopPPresent { get; init; }

    public bool HasAgentInitiator { get; init; }

    public bool Vision { get; init; }

    public bool VisionAfterCompaction { get; init; }

    public SubagentMarkerPayload? Marker { get; init; }
}
