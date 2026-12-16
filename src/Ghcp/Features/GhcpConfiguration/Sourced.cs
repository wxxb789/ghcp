namespace Ghcp.Features.GhcpConfiguration;

public readonly record struct Sourced<T>(T Value, GhcpOptionSource Source);
