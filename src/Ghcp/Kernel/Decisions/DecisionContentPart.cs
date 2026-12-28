namespace Ghcp.Kernel.Decisions;

/// <summary>One message content or tool-output part.</summary>
public sealed class DecisionContentPart
{
    public enum ContentPartKind
    {
        InputText,
        InputImage,
        InputJson,
        OutputText,
        Refusal,
    }

    private DecisionContentPart(
        ContentPartKind kind,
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

    public ContentPartKind Kind { get; }

    public string? Text { get; }

    public string? RefusalText { get; }

    public string? ImageUrl { get; }

    public string? Detail { get; }

    public bool HasPromptCacheBreakpoint { get; }

    public string? PromptCacheBreakpointMode { get; }

    public ReadOnlyMemory<byte> JsonDataRaw { get; }

    public string TypeName => Kind switch
    {
        ContentPartKind.InputText => "input_text",
        ContentPartKind.InputImage => "input_image",
        ContentPartKind.InputJson => "input_json",
        ContentPartKind.OutputText => "output_text",
        ContentPartKind.Refusal => "refusal",
        _ => throw new InvalidOperationException("Unknown decision content part kind."),
    };

    public static DecisionContentPart ForText(
        string text,
        bool hasPromptCacheBreakpoint = false,
        string? promptCacheBreakpointMode = null) =>
        new(ContentPartKind.InputText, text, null, null, null, hasPromptCacheBreakpoint, promptCacheBreakpointMode, default);

    public static DecisionContentPart ForImage(
        string imageUrl,
        string? detail = null,
        bool hasPromptCacheBreakpoint = false,
        string? promptCacheBreakpointMode = null) =>
        new(ContentPartKind.InputImage, null, null, imageUrl, detail, hasPromptCacheBreakpoint, promptCacheBreakpointMode, default);

    public static DecisionContentPart ForJson(ReadOnlyMemory<byte> data) =>
        new(ContentPartKind.InputJson, null, null, null, null, false, null, data);

    public static DecisionContentPart ForOutputText(string text) =>
        new(ContentPartKind.OutputText, text, null, null, null, false, null, default);

    public static DecisionContentPart ForRefusal(string refusal) =>
        new(ContentPartKind.Refusal, null, refusal, null, null, false, null, default);
}
