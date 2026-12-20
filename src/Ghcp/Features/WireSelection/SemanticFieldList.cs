using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.WireSelection;

/// <summary>Fields whose Chat translation would change a semantic constraint, in rejection precedence order.</summary>
public static class SemanticFieldList
{
    internal static IReadOnlyDictionary<AnthropicRequestField, (string Path, string Code, string Reason)> Fields { get; } =
        new Dictionary<AnthropicRequestField, (string, string, string)>
        {
            [AnthropicRequestField.OutputFormat] = ("output_config.format", "unsupported_output_config_format",
                "A schema constrains the response; Messages Chat strategy rejects it before translation (src/routes/messages/strategy-registry.ts:177-183)."),
            [AnthropicRequestField.ServiceTier] = ("service_tier", "unsupported_service_tier",
                "Chat cannot promise the requested service tier (src/adapters/anthropic-messages-adapter.ts:225-233)."),
            [AnthropicRequestField.BuiltinTool] = ("tools[*]", "unsupported_server_tool",
                "A built-in/toolset is not a function declaration (src/adapters/anthropic-messages-adapter.ts:235-244)."),
            [AnthropicRequestField.InlineToolDefinition] = ("messages[*].content[*].definition", "unsupported_tool_addition_definition",
                "Chat cannot add a new tool in mid-conversation (src/translator/anthropic/tool-change.ts:37-44)."),
        };

    public static ProxyError OutputFormatError { get; } = new(
        ProxyErrorKind.InvalidRequest,
        400,
        "Anthropic output_config.format requires a model whose native Messages endpoint accepts output_config, or Responses endpoint support.",
        Param: Fields[AnthropicRequestField.OutputFormat].Path,
        Code: Fields[AnthropicRequestField.OutputFormat].Code);
}
