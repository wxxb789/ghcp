namespace Ghcp.Features.GhcpConfiguration;

/// <summary>The three Claude-family fallback targets the banner prints.</summary>
public sealed record ModelFallbackValues(string ClaudeOpus, string ClaudeSonnet, string ClaudeHaiku);
