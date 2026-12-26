namespace Ghcp.Features.GitHubEnterpriseDomain;

/// <summary>
/// GitHub web and API base URLs for a GHE domain (<c>src/clients/ghe-domain.ts:79-88</c>). Explicit
/// process-wide base-URL overrides win over both the public defaults and a per-account domain
/// (delta <c>ghe-base-url-override</c>).
/// </summary>
public sealed record GitHubEnterpriseUrls(Uri BaseUrl, Uri ApiBaseUrl)
{
    public static readonly Uri PublicBaseUrl = new("https://github.com/", UriKind.Absolute);
    public static readonly Uri PublicApiBaseUrl = new("https://api.github.com/", UriKind.Absolute);

    public static GitHubEnterpriseUrls Build(string? gheDomain)
    {
        if (string.IsNullOrEmpty(gheDomain))
        {
            return new GitHubEnterpriseUrls(PublicBaseUrl, PublicApiBaseUrl);
        }

        string domain = GheDomainNormalizer.Normalize(gheDomain);
        return new GitHubEnterpriseUrls(
            new Uri($"https://{domain}/", UriKind.Absolute),
            new Uri($"https://api.{domain}/", UriKind.Absolute));
    }

    public static GitHubEnterpriseUrls Resolve(string? gheDomain, Uri? baseUrlOverride, Uri? apiBaseUrlOverride)
    {
        GitHubEnterpriseUrls derived = Build(gheDomain);
        return new GitHubEnterpriseUrls(
            baseUrlOverride is not null ? EnsureTrailingSlash(baseUrlOverride) : derived.BaseUrl,
            apiBaseUrlOverride is not null ? EnsureTrailingSlash(apiBaseUrlOverride) : derived.ApiBaseUrl);
    }

    private static Uri EnsureTrailingSlash(Uri uri)
    {
        string absolute = uri.AbsoluteUri;
        return absolute.EndsWith('/') ? uri : new Uri(absolute + "/", UriKind.Absolute);
    }
}
