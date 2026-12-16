using Ghcp.Platform;

namespace Ghcp.Features.GhcpConfiguration;

public static class GhcpApiBaseUrl
{
    public const string Default = "https://api.github.com/";

    public const string DefaultGitHubBase = "https://github.com/";

    public static bool TryCreate(string text, out Uri? uri, out string? error) =>
        TryCreate(text, "GitHub API base URL", out uri, out error);

    public static bool TryCreateGitHubBase(string text, out Uri? uri, out string? error) =>
        TryCreate(text, "GitHub base URL", out uri, out error);

    public static bool TryCreateGitHubBase(string text, string label, out Uri? uri, out string? error) =>
        TryCreate(text, label, out uri, out error);

    /// <summary>
    /// security.md "Upstream proxy and overrides": https, or http to a loopback host; no user info,
    /// query or fragment. The error never repeats the value, so user info cannot leak.
    /// </summary>
    public static bool TryCreate(string text, string label, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed))
        {
            error = $"invalid {label}: not an absolute URL";
            return false;
        }

        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
        {
            error = $"invalid {label}: user info, query and fragment are not allowed";
            return false;
        }

        bool https = parsed.Scheme == Uri.UriSchemeHttps;
        bool loopbackHttp = parsed.Scheme == Uri.UriSchemeHttp && OpenUrlValidation.IsLoopbackHost(parsed.Host);

        if (!https && !loopbackHttp)
        {
            error = $"invalid {label}: https is required unless the host is loopback";
            return false;
        }

        uri = new Uri(parsed.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        return true;
    }
}
