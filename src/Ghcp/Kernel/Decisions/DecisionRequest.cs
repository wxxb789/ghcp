namespace Ghcp.Kernel.Decisions;

/// <summary>The typed OpenAI Decisions public request.</summary>
public sealed class DecisionRequest
{
    public DecisionRequest(
        string model,
        bool inputIsString,
        string? inputText,
        IReadOnlyList<DecisionInputItem>? inputItems,
        DecisionQuestionSet questions,
        string? safetyIdentifier,
        string? promptCacheKey,
        bool hasPromptCacheOptions,
        string? promptCacheMode,
        string? promptCacheTtl)
    {
        Model = model;
        InputIsString = inputIsString;
        InputText = inputText;
        InputItems = inputItems ?? Array.Empty<DecisionInputItem>();
        Questions = questions;
        SafetyIdentifier = safetyIdentifier;
        PromptCacheKey = promptCacheKey;
        HasPromptCacheOptions = hasPromptCacheOptions;
        PromptCacheMode = promptCacheMode;
        PromptCacheTtl = promptCacheTtl;
    }

    public string Model { get; }

    public bool InputIsString { get; }

    public string? InputText { get; }

    public IReadOnlyList<DecisionInputItem> InputItems { get; }

    public DecisionQuestionSet Questions { get; }

    public string? SafetyIdentifier { get; }

    public string? PromptCacheKey { get; }

    public bool HasPromptCacheOptions { get; }

    public string? PromptCacheMode { get; }

    public string? PromptCacheTtl { get; }
}
