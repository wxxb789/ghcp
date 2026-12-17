using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.StartCommand;

public sealed record GitHubTokenOrigin(string Token, string? Login, GhcpOptionSource Source);
