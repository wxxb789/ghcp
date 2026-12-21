namespace Ghcp.Kernel.JsonRewrite;

public enum JsonPatchPredicate
{
    None = 0,
    Null,
    Falsy,
    CurrentSpellingPresent,
    ChatEmptyToolCalls,
    SubagentMarkerEmptied,
    ChatDeltaRoleDropped,
    MessagesPlaceholderThinking,
    ResponsesUnresolvableItem,
    ResponsesBeforeLatestCompaction,
    ResponsesMessagePhase,
    MessagesUserTextCitations,
    MessagesCacheControlExtraKeys,
    ResponsesMarkerString,
    ResponsesToolNeedsNormalization,
}
