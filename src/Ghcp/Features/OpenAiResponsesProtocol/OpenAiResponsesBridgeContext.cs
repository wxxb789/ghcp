namespace Ghcp.Features.OpenAiResponsesProtocol;

public enum OpenAiResponsesBridgeToolKind
{
    Function,
    Custom,
}

/// <summary>One alias in the bridge tool map: the canonical Responses identity behind the Chat name.</summary>
public sealed record OpenAiResponsesBridgeTool(
    OpenAiResponsesBridgeToolKind Kind,
    string Name,
    string? Namespace);

/// <summary>A declared tool_choice reference kept for the response-side choice validation.</summary>
public sealed record OpenAiResponsesBridgeToolReference(string Type, string Name, string? Namespace);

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
