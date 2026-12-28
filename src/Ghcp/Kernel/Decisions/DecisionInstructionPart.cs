namespace Ghcp.Kernel.Decisions;

/// <summary>One public decisions question instruction part (input_text, input_image or input_json).</summary>
public sealed class DecisionInstructionPart
{
    public enum InstructionPartKind
    {
        InputText,
        InputImage,
        InputJson,
    }

    private DecisionInstructionPart(
        InstructionPartKind kind,
        string? text,
        string? imageUrl,
        string? detail,
        bool hasPromptCacheBreakpoint,
        string? promptCacheBreakpointMode,
        ReadOnlyMemory<byte> jsonDataRaw)
    {
        Kind = kind;
        Text = text;
        ImageUrl = imageUrl;
        Detail = detail;
        HasPromptCacheBreakpoint = hasPromptCacheBreakpoint;
        PromptCacheBreakpointMode = promptCacheBreakpointMode;
        JsonDataRaw = jsonDataRaw;
    }

    public InstructionPartKind Kind { get; }

    public string? Text { get; }

    public string? ImageUrl { get; }

    public string? Detail { get; }

    public bool HasPromptCacheBreakpoint { get; }

    public string? PromptCacheBreakpointMode { get; }

    public ReadOnlyMemory<byte> JsonDataRaw { get; }

    public static DecisionInstructionPart ForText(
        string text,
        bool hasPromptCacheBreakpoint = false,
        string? promptCacheBreakpointMode = null) =>
        new(InstructionPartKind.InputText, text, null, null, hasPromptCacheBreakpoint, promptCacheBreakpointMode, default);

    public static DecisionInstructionPart ForImage(
        string imageUrl,
        string? detail = null,
        bool hasPromptCacheBreakpoint = false,
        string? promptCacheBreakpointMode = null) =>
        new(InstructionPartKind.InputImage, null, imageUrl, detail, hasPromptCacheBreakpoint, promptCacheBreakpointMode, default);

    public static DecisionInstructionPart ForJson(ReadOnlyMemory<byte> data) =>
        new(InstructionPartKind.InputJson, null, null, null, false, null, data);
}
