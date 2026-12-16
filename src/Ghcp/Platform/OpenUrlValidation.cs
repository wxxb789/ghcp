using System.Net;

namespace Ghcp.Platform;

public static class OpenUrlValidation
{
    public static void Validate(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!url.IsAbsoluteUri)
        {
            throw new ArgumentException("Browser URL must be absolute.", nameof(url));
        }

        bool https = string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool loopbackHttp =
            string.Equals(url.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && IsLoopbackHost(url.Host);

        if (!https && !loopbackHttp)
        {
            throw new ArgumentException(
                $"Refusing to open URL with unsupported scheme or non-loopback http host: {url.Scheme}.",
                nameof(url));
        }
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
