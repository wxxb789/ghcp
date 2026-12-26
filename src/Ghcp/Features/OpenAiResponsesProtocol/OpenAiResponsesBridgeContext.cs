namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>Everything the Responses response/stream encoders need from the original request.</summary>
public sealed class OpenAiResponsesBridgeContext
{
    public const int MaxOutputCharsLimit = 2_000_000;
    public const int MinOutputChars = 16_384;
    public const int OutputCharsPerToken = 16;

    public string RequestModel { get; init; } = string.Empty;

    public OpenAiResponsesEcho Echo { get; init; } = new();

    public IReadOnlyDictionary<string, OpenAiResponsesBridgeTool> ToolMap { get; init; } =
        new Dictionary<string, OpenAiResponsesBridgeTool>(StringComparer.Ordinal);

    public bool? ParallelToolCalls { get; init; }

    public bool ToolChoiceRequired { get; init; }

    public bool ToolChoiceNone { get; init; }

    public OpenAiResponsesBridgeToolReference[]? AllowedTools { get; init; }

    /// <summary>The effective Chat request max_completion_tokens including a catalog default.</summary>
    public double? EffectiveMaxOutputTokens { get; init; }

    public int OutputCharLimit
    {
        get
        {
            double? tokens = EffectiveMaxOutputTokens;
            if (tokens is { } value && double.IsFinite(value))
            {
                return (int)Math.Min(MaxOutputCharsLimit, Math.Max(MinOutputChars, value * OutputCharsPerToken));
            }

            return MaxOutputCharsLimit;
        }
    }
}
