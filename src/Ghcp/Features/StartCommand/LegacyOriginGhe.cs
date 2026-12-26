using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.StartCommand;

/// <summary>
/// The effective GHE context for a legacy origin resolution: the domain to persist on an unnamed
/// device-flow write and the config store that records it in `config.json`.
/// </summary>
public sealed record LegacyOriginGhe(string? EffectiveDomain, ConfigFileStore? ConfigStore);
