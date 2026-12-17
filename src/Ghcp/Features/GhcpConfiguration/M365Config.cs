using System.Text.Json;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// The `m365` object: ghc-proxy's keys, with endpoints trimmed and `endpoints` deduplicated.
/// Sub-keys outside ghc-proxy's schema are kept for Goal 0019b (`authBackends`).
/// </summary>
public sealed record M365Config(
    string? Account,
    string? Upn,
    Uri? Endpoint,
    IReadOnlyList<Uri>? Endpoints,
    IReadOnlyDictionary<string, JsonElement> Extensions);
