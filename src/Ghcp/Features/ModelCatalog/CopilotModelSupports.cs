using System.Text.Json.Serialization;

namespace Ghcp.Features.ModelCatalog;

/// <summary>
/// The advertised capability flags ghc-proxy reads from `/models` (`capabilities.supports`). Raw and
/// nullable: a missing flag stays null so the projection never invents a value.
/// </summary>
public sealed class CopilotModelSupports
{
    [JsonPropertyName("adaptive_thinking")]
    public bool? AdaptiveThinking { get; set; }

    [JsonPropertyName("structured_outputs")]
    public bool? StructuredOutputs { get; set; }

    [JsonPropertyName("reasoning_effort")]
    public List<string>? ReasoningEffort { get; set; }
}
