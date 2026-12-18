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
    MessagesUserTextCitations,
    MessagesCacheControlExtraKeys,
}
