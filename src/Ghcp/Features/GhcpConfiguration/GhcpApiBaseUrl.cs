using System.Net;

namespace Ghcp.Features.GhcpConfiguration;

public static class GhcpApiBaseUrl
{
    public const string Default = "https://api.github.com/";

    public static bool TryCreate(string text, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed))
        {
            error = $"invalid GitHub API base URL: {text}";
            return false;
        }

        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
        {
            error = "invalid GitHub API base URL: user info, query and fragment are not allowed";
            return false;
        }

        bool https = parsed.Scheme == Uri.UriSchemeHttps;
        bool loopbackHttp = parsed.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(parsed.Host);

        if (!https && !loopbackHttp)
        {
            error = "invalid GitHub API base URL: https is required unless the host is loopback";
            return false;
        }

        uri = new Uri(parsed.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        return true;
    }

    private static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address);
    }
}
