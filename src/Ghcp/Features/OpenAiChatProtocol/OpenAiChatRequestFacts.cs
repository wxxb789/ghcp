using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed class OpenAiChatRequestFacts
{
    private JsonRewriteNode? _root;

    internal OpenAiChatRequestFacts(
        ReadOnlyMemory<byte> body,
        string model,
        RequestFacts genericFacts,
        bool hasMarker,
        SubagentMarkerPayload? marker,
        bool hasImage,
        bool hasAssistantOrTool,
        bool hadBom,
        int? firstSystemOrDeveloperIndex,
        int? lastNonUserIndex,
        int? lastToolIndex,
        bool maxTokensNonNull,
        bool maxCompletionTokensNonNull,
        bool promptCacheRetentionPresent,
        bool promptCacheRetentionNonNull,
        bool functionsNonNull,
        bool toolsNonNull,
        bool functionCallNonNull,
        bool toolChoiceNonNull,
        bool thinkingBudgetNonNull,
        double thinkingBudgetValue,
        bool reasoningEffortNonNull,
        string? reasoningEffort,
        bool streamTrue,
        bool streamOptionsNonNull,
        int toolsCount,
        int functionsCount,
        MessageFact[]? messages,
        IReadOnlyList<string>? lossyEffects)
    {
        Body = body;
        Model = model;
        GenericFacts = genericFacts;
        HasMarker = hasMarker;
        Marker = marker;
        HasImage = hasImage;
        HasAssistantOrTool = hasAssistantOrTool;
        HadBom = hadBom;
        FirstSystemOrDeveloperIndex = firstSystemOrDeveloperIndex;
        LastNonUserIndex = lastNonUserIndex;
        LastToolIndex = lastToolIndex;
        MaxTokensNonNull = maxTokensNonNull;
        MaxCompletionTokensNonNull = maxCompletionTokensNonNull;
        PromptCacheRetentionPresent = promptCacheRetentionPresent;
        PromptCacheRetentionNonNull = promptCacheRetentionNonNull;
        FunctionsNonNull = functionsNonNull;
        ToolsNonNull = toolsNonNull;
        FunctionCallNonNull = functionCallNonNull;
        ToolChoiceNonNull = toolChoiceNonNull;
        ThinkingBudgetNonNull = thinkingBudgetNonNull;
        ThinkingBudgetValue = thinkingBudgetValue;
        ReasoningEffortNonNull = reasoningEffortNonNull;
        ReasoningEffort = reasoningEffort;
        StreamTrue = streamTrue;
        StreamOptionsNonNull = streamOptionsNonNull;
        ToolsCount = toolsCount;
        FunctionsCount = functionsCount;
        Messages = messages;
        LossyEffects = lossyEffects;
    }

    internal ReadOnlyMemory<byte> Body { get; }

    public JsonRewriteNode Root => _root ??= JsonRewriteParser.Parse(Body, rejectDuplicateKeys: true).Root!;

    public string Model { get; }

    public RequestFacts GenericFacts { get; }

    public bool HasMarker { get; }

    public SubagentMarkerPayload? Marker { get; }

    public bool HasImage { get; }

    public bool HasAssistantOrTool { get; }

    public bool HadBom { get; }

    public int? FirstSystemOrDeveloperIndex { get; }

    public int? LastNonUserIndex { get; }

    public int? LastToolIndex { get; }

    internal bool MaxTokensNonNull { get; }

    internal bool MaxCompletionTokensNonNull { get; }

    internal bool PromptCacheRetentionPresent { get; }

    internal bool PromptCacheRetentionNonNull { get; }

    internal bool FunctionsNonNull { get; }

    internal bool ToolsNonNull { get; }

    internal bool FunctionCallNonNull { get; }

    internal bool ToolChoiceNonNull { get; }

    internal bool ThinkingBudgetNonNull { get; }

    internal double ThinkingBudgetValue { get; }

    internal bool ReasoningEffortNonNull { get; }

    internal string? ReasoningEffort { get; }

    internal bool ReasoningEffortRequested { get; init; }

    internal bool ParallelToolCalls { get; init; }

    internal bool StructuredOutputRequested { get; init; }

    internal bool FallbackVision { get; init; }

    internal int EffectiveToolCount { get; init; }

    internal bool StreamTrue { get; }

    internal bool StreamOptionsNonNull { get; }

    internal int ToolsCount { get; }

    internal int FunctionsCount { get; }

    internal MessageFact[]? Messages { get; }

    internal IReadOnlyList<string>? LossyEffects { get; }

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
