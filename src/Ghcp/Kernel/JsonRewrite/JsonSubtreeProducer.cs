namespace Ghcp.Kernel.JsonRewrite;

public enum JsonSubtreeProducer
{
    None = 0,
    ChatMessageContentNormalize,
    ChatStopToArray,
    ChatToolChoiceNormalize,
    ChatToolNormalize,
    ChatLegacyFunctionsToTools,
    ChatLegacyFunctionCallToToolChoice,
    ChatLegacyFunctionMessage,
    MessagesOutputFormatToOutputConfig,
    MessagesThinkingToAdaptive,
    MessagesSearchResultFlatten,
    ResponsesToolNormalize,
}
