namespace Ghcp.Kernel.UpstreamCredentials;

public sealed record UpstreamBearer
{
    public UpstreamBearer(
        Uri apiBase,
        string token,
        DateTimeOffset expiresAt,
        UpstreamHeaderProfile profile = UpstreamHeaderProfile.Copilot)
    {
        ArgumentNullException.ThrowIfNull(apiBase);

        if (!apiBase.IsAbsoluteUri)
        {
            throw new ArgumentException("Upstream API base must be absolute.", nameof(apiBase));
        }

        if (string.IsNullOrEmpty(token))
        {
            throw new ArgumentException("Upstream bearer token must not be empty.", nameof(token));
        }

        ApiBase = EnsureTrailingSlash(apiBase);
        Token = token;
        ExpiresAt = expiresAt;
        Profile = profile;
    }

    public Uri ApiBase { get; }

    public string Token { get; }

    public DateTimeOffset ExpiresAt { get; }

    public UpstreamHeaderProfile Profile { get; }

    public override string ToString() => $"UpstreamBearer({ApiBase}, expiresAt={ExpiresAt:O})";

    private static Uri EnsureTrailingSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/", UriKind.Absolute);
}
