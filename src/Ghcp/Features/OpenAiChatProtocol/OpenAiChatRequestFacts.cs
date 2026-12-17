using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed class OpenAiChatRequestFacts
{
    private JsonRewriteNode? _root;

    internal ReadOnlyMemory<byte> Body { get; init; }

    public JsonRewriteNode Root => _root ??= JsonRewriteParser.Parse(Body, rejectDuplicateKeys: true).Root!;

    internal void SetDomRoot(JsonRewriteNode root) => _root = root;

    public required string Model { get; init; }

    public required RequestFacts GenericFacts { get; init; }

    public required bool HasMarker { get; init; }

    public SubagentMarkerPayload? Marker { get; init; }

    public required bool HasImage { get; init; }

    public required bool HasAssistantOrTool { get; init; }

    public required bool HadBom { get; init; }

    public int? FirstSystemOrDeveloperIndex { get; init; }

    public int? LastNonUserIndex { get; init; }

    public int? LastToolIndex { get; init; }

    internal bool MaxTokensNonNull { get; init; }

    internal bool MaxCompletionTokensNonNull { get; init; }

    internal bool PromptCacheRetentionPresent { get; init; }

    internal bool PromptCacheRetentionNonNull { get; init; }

    internal bool FunctionsNonNull { get; init; }

    internal bool ToolsNonNull { get; init; }

    internal bool FunctionCallNonNull { get; init; }

    internal bool ToolChoiceNonNull { get; init; }

    internal bool ThinkingBudgetNonNull { get; init; }

    internal double ThinkingBudgetValue { get; init; }

    internal bool ReasoningEffortNonNull { get; init; }

    internal string? ReasoningEffort { get; init; }

    internal bool StreamTrue { get; init; }

    internal bool StreamOptionsNonNull { get; init; }

    internal int ToolsCount { get; init; } = -1;

    internal int FunctionsCount { get; init; } = -1;

    internal MessageFact[]? Messages { get; init; }

    internal IReadOnlyList<string>? LossyEffects { get; init; }

    internal enum MessageRole : byte
    {
        User = 1,
        Assistant = 2,
        System = 3,
        Tool = 4,
        Developer = 5,
        Function = 6,
    }

    internal readonly struct MessageFact
    {
        public const byte FunctionCallObjectFlag = 1;
        public const byte ToolCallsNonNullFlag = 2;
        public const byte ToolCallIdNonNullFlag = 4;

        public MessageFact(MessageRole role, byte flags)
        {
            Role = role;
            Flags = flags;
        }

        public MessageRole Role { get; }

        public byte Flags { get; }
    }
}
