namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// Typed partial update for the `m365` object of `config.json` (Goal 0019c): an unset field leaves the
/// stored property untouched, a cleared string field (null) removes it, and unknown sub-keys survive.
/// </summary>
public sealed record M365ConfigUpdate
{
    public bool HasAccount { get; init; }

    public string? Account { get; init; }

    public bool HasUpn { get; init; }

    public string? Upn { get; init; }

    public bool HasEndpoint { get; init; }

    public Uri? Endpoint { get; init; }

    public bool HasEndpoints { get; init; }

    public IReadOnlyList<Uri>? Endpoints { get; init; }

    public bool HasAuthBackends { get; init; }

    public IReadOnlyList<string>? AuthBackends { get; init; }

    public bool HasChanges =>
        HasAccount || HasUpn || HasEndpoint || HasEndpoints || HasAuthBackends;

    public M365ConfigUpdate WithAccount(string? account) =>
        this with { HasAccount = true, Account = account };
}
