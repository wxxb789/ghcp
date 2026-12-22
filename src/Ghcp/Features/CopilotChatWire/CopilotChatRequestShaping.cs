using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Copilot shaping shared by the wire patch plan and the translated request writer.</summary>
internal static class CopilotChatRequestShaping
{
    internal const string CacheControlKey = "copilot_cache_control";
    internal const string ReasoningEffortKey = "reasoning_effort";
    internal const string ThinkingBudgetKey = "thinking_budget";
    internal const string StreamOptionsKey = "stream_options";

    internal static readonly JsonRewriteValue CacheControl = JsonRewriteValue.FromRawJson("{\"type\":\"ephemeral\"}");
    internal static readonly JsonRewriteValue IncludeUsage = JsonRewriteValue.FromRawJson("{\"include_usage\":true}");

    // Both profiles use these thresholds; only Claude retains the budget. Copilot accepts
    // advertised Claude reasoning levels, including max (ghc-proxy profile.ts:27-34, 2026-07-26).
    internal static (string? Effort, double? Budget) ThinkingProfile(string model, double? budget, string? effort) =>
        (effort ?? (budget switch { null => null, <= 8000 => "low", <= 24000 => "medium", _ => "high" }),
            model.StartsWith("claude", StringComparison.Ordinal) ? budget : null);

    internal static JsonRewriteValue? StreamOptions(bool? stream) => stream is true ? IncludeUsage : null;

    internal static ChatCacheCheckpoints CacheCheckpoints(int? firstSystemOrDeveloper, int? lastToolDeclaration, int? lastNonUser) =>
        new(firstSystemOrDeveloper, lastToolDeclaration, lastNonUser == firstSystemOrDeveloper ? null : lastNonUser);

    internal static Dictionary<string, string> Headers(
        CopilotRequestContext context,
        bool hasAssistantOrTool,
        bool hasImage) => InitiatorResolution.BuildChatHeaders(context, hasAssistantOrTool, hasImage);

    internal static Dictionary<string, string> Headers(ConversationClientContext context, bool hasAssistantOrTool, bool hasImage) =>
        Headers(new CopilotRequestContext
        {
            InteractionType = context.InteractionType,
            InteractionId = context.InteractionId,
            AgentTaskId = context.AgentTaskId,
            ParentAgentTaskId = context.ParentAgentTaskId,
            ClientSessionId = context.ClientSessionId,
            ClientMachineId = context.ClientMachineId,
        }, hasAssistantOrTool, hasImage);

    internal readonly record struct ChatCacheCheckpoints(int? FirstSystemOrDeveloper, int? LastToolDeclaration, int? LastNonUser)
    {
        internal bool OnMessage(int index) => index == FirstSystemOrDeveloper || index == LastNonUser;

        internal bool OnTool(int index) => index == LastToolDeclaration;
    }
}
