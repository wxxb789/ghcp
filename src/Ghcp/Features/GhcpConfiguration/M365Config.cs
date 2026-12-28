using System.Text.Json;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// The `m365` object: ghc-proxy's keys, with endpoints trimmed and `endpoints` deduplicated.
/// `authBackends` is ghcp-only typed configuration; unknown sub-keys stay in `Extensions`.
/// </summary>
public sealed record M365Config(
    string? Account,
    string? Upn,
    Uri? Endpoint,
    IReadOnlyList<Uri>? Endpoints,
    IReadOnlyDictionary<string, JsonElement> Extensions,
    IReadOnlyList<string>? AuthBackends = null);
