namespace Ghcp.Kernel.Decisions;

/// <summary>One message content or tool-output part.</summary>
public sealed class DecisionContentPart
{
    public enum PartKind
    {
        InputText,
        InputImage,
        InputJson,
        OutputText,
        Refusal,
    }

    private DecisionContentPart(
        PartKind kind,
        string? text,
        string? refusalText,
        string? imageUrl,
        string? detail,
        bool hasPromptCacheBreakpoint,
        string? promptCacheBreakpointMode,
        ReadOnlyMemory<byte> jsonDataRaw)
    {
        Kind = kind;
        Text = text;
        RefusalText = refusalText;
        ImageUrl = imageUrl;
        Detail = detail;
        HasPromptCacheBreakpoint = hasPromptCacheBreakpoint;
        PromptCacheBreakpointMode = promptCacheBreakpointMode;
        JsonDataRaw = jsonDataRaw;
    }

    public PartKind Kind { get; }

    public string? Text { get; }

    public string? RefusalText { get; }

    public string? ImageUrl { get; }

    public string? Detail { get; }

    public bool HasPromptCacheBreakpoint { get; }

    public string? PromptCacheBreakpointMode { get; }

    public ReadOnlyMemory<byte> JsonDataRaw { get; }

    public string TypeName => Kind switch
    {
        PartKind.InputText => "input_text",
        PartKind.InputImage => "input_image",
        PartKind.InputJson => "input_json",
        PartKind.OutputText => "output_text",
        PartKind.Refusal => "refusal",
        _ => throw new InvalidOperationException("Unknown decision content part kind."),
    };

    public static DecisionContentPart ForText(
        string text,
        bool hasPromptCacheBreakpoint = false,
        string? promptCacheBreakpointMode = null) =>
        new(PartKind.InputText, text, null, null, null, hasPromptCacheBreakpoint, promptCacheBreakpointMode, default);

    public static DecisionContentPart ForImage(
        string imageUrl,
        string? detail = null,
        bool hasPromptCacheBreakpoint = false,
        string? promptCacheBreakpointMode = null) =>
        new(PartKind.InputImage, null, null, imageUrl, detail, hasPromptCacheBreakpoint, promptCacheBreakpointMode, default);

    public static DecisionContentPart ForJson(ReadOnlyMemory<byte> data) =>
        new(PartKind.InputJson, null, null, null, null, false, null, data);

    public static DecisionContentPart ForOutputText(string text) =>
        new(PartKind.OutputText, text, null, null, null, false, null, default);

    public static DecisionContentPart ForRefusal(string refusal) =>
        new(PartKind.Refusal, null, refusal, null, null, false, null, default);
}
