using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.MessagesCountTokens;

/// <summary>
/// Everything the counter needs that the token-count Chat body cannot carry: the client's model id (the
/// family source), the catalog encoding name, the request's `anthropic-beta`, and the built-in tools the
/// handler split off before encoding.
/// </summary>
public sealed record TokenCountParameters(ReadOnlyMemory<byte> ChatBody, string RequestedModel)
{
    /// <summary>The resolved catalog row's `capabilities.tokenizer`, if the catalog advertised one.</summary>
    public string? RequestedEncoding { get; init; }

    /// <summary>The request's `anthropic-beta` header, which suppresses the tool overhead for mcp tools.</summary>
    public string? AnthropicBeta { get; init; }

    /// <summary>Function tool names the counted body declares; `mcp__*` suppresses the family overhead.</summary>
    public string[] FunctionToolNames { get; init; } = [];

    /// <summary>`browser_toolset_20260801` (7550) and `computer_toolset_20260801` (4590) summed.</summary>
    public long CalibratedBuiltinTokens { get; init; }

    /// <summary>Every other built-in tool, as the raw Anthropic object the request carried.</summary>
    public ReadOnlyMemory<byte>[] UncalibratedBuiltinTools { get; init; } = [];
}
