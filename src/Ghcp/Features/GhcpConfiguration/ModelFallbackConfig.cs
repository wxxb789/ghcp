namespace Ghcp.Features.GhcpConfiguration;

/// <summary>The `modelFallback` object of config.json (each family optional).</summary>
public sealed record ModelFallbackConfig(string? ClaudeOpus, string? ClaudeSonnet, string? ClaudeHaiku);
