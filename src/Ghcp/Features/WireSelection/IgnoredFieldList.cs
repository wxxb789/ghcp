namespace Ghcp.Features.WireSelection;

/// <summary>Known Messages losses and the stable effect for each omitted or flattened occurrence.</summary>
internal static class IgnoredFieldList
{
    internal static IReadOnlyDictionary<AnthropicRequestField, (string Reason, string? NamedEffect)> Fields { get; } =
        new Dictionary<AnthropicRequestField, (string, string?)>
        {
            [AnthropicRequestField.CacheControl] = ("Chat derives its own cache checkpoints, independent of client hints.", null),
            [AnthropicRequestField.Citations] = ("Chat messages do not carry Messages citation metadata.", null),
            [AnthropicRequestField.MetadataExtension] = ("Only metadata.user_id is used for Chat.", null),
            [AnthropicRequestField.OutputConfigExtension] = ("Only output_config.effort is mapped; format is semantic.", null),
            [AnthropicRequestField.ContextManagement] = ("Chat has no context-management directives.", null),
            [AnthropicRequestField.Container] = ("Chat cannot reuse a Messages container.", null),
            [AnthropicRequestField.McpServers] = ("Chat translates function declarations, not MCP server connections.", null),
            [AnthropicRequestField.ParallelToolUse] = ("ghc-proxy maps tool_choice.type and name, not disable_parallel_tool_use.", null),
            [AnthropicRequestField.ToolCallServer] = ("A translated function call carries a name, not an MCP server.", null),
            [AnthropicRequestField.DeferredToolLoading] = ("Chat sends function declarations eagerly.", null),
            [AnthropicRequestField.ToolStrict] = ("The reference maps a declaration to its name, description and parameters only.", null),
            [AnthropicRequestField.NullLegacyFormat] = ("A null legacy format does not supply a schema to upgrade.", null),
            [AnthropicRequestField.DisabledReasoningEffort] = ("Disabled thinking overrides the supplied effort.", null),
            [AnthropicRequestField.AdaptiveReasoningBudget] = ("Chat needs a concrete reasoning budget for adaptive thinking.", "lossy_adaptive_budget_synthesized"),
            [AnthropicRequestField.ToolResultErrorFlag] = ("A Chat tool result has no error flag.", "lossy_tool_result_error_flag_dropped"),
            [AnthropicRequestField.ServerToolResultContent] = ("Chat carries structured server results as JSON text.", "lossy_server_tool_result_stringified"),
            [AnthropicRequestField.ReasoningHistory] = ("Messages reasoning history is not included in the Chat prompt.", "lossy_thinking_omitted_from_prompt"),
            [AnthropicRequestField.SearchResult] = ("Chat carries search-result text rather than its block type.", "lossy_search_result_flattened"),
            [AnthropicRequestField.Document] = ("Chat carries inlined text or a reference rather than the attachment.", "lossy_document_flattened"),
            [AnthropicRequestField.ToolReference] = ("Chat carries a textual reference to the already-declared tool.", "lossy_tool_reference_flattened"),
            [AnthropicRequestField.ToolAdditionReference] = ("The referenced tool is already available through tools.", null),
            [AnthropicRequestField.ToolRemoval] = ("Chat cannot remove a declared tool mid-conversation.", "lossy_system_tool_removal_flattened"),
            [AnthropicRequestField.AssistantInterleaving] = ("Chat separates text, calls, and results instead of interleaving blocks.", "lossy_interleaving_flattened"),
            [AnthropicRequestField.UnknownField] = ("Wire extensions with no Chat mapping do not cross protocols.", null),
        };

    internal static string Effect(AnthropicRequestField field, string path = "") =>
        Fields[field].NamedEffect ?? $"lossy_field_ignored:{path}";

    internal static string ExtensionEffect(string path)
    {
        AnthropicRequestField field = path switch
        {
            "context_management" => AnthropicRequestField.ContextManagement,
            "container" => AnthropicRequestField.Container,
            "mcp_servers" => AnthropicRequestField.McpServers,
            "tool_choice.disable_parallel_tool_use" => AnthropicRequestField.ParallelToolUse,
            "tools[*].defer_loading" => AnthropicRequestField.DeferredToolLoading,
            "tools[*].strict" => AnthropicRequestField.ToolStrict,
            "messages[*].content[*].server_name" => AnthropicRequestField.ToolCallServer,
            "output_format" => AnthropicRequestField.NullLegacyFormat,
            "citations" => AnthropicRequestField.Citations,
            "cache_control" => AnthropicRequestField.CacheControl,
            _ when path.StartsWith("metadata.", StringComparison.Ordinal) => AnthropicRequestField.MetadataExtension,
            _ when path.StartsWith("output_config.", StringComparison.Ordinal) => AnthropicRequestField.OutputConfigExtension,
            _ when path.EndsWith(".citations", StringComparison.Ordinal) => AnthropicRequestField.Citations,
            _ when path.EndsWith(".cache_control", StringComparison.Ordinal) => AnthropicRequestField.CacheControl,
            _ => AnthropicRequestField.UnknownField,
        };

        return Effect(field, path);
    }
}
