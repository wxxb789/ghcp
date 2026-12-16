namespace Ghcp.Features.UpstreamDispatch;

public sealed class CopilotUpstream
{
    public CopilotUpstream(Uri apiBase, string bearerToken)
    {
        ArgumentNullException.ThrowIfNull(apiBase);

        if (!apiBase.IsAbsoluteUri)
        {
            throw new ArgumentException("Copilot API base must be absolute.", nameof(apiBase));
        }

        if (string.IsNullOrEmpty(bearerToken))
        {
            throw new ArgumentException("Copilot bearer token must not be empty.", nameof(bearerToken));
        }

        ApiBase = EnsureTrailingSlash(apiBase);
        BearerToken = bearerToken;
    }

    public Uri ApiBase { get; }

    public string BearerToken { get; }

    public override string ToString() => $"CopilotUpstream({ApiBase})";

    private static Uri EnsureTrailingSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/", UriKind.Absolute);
}
