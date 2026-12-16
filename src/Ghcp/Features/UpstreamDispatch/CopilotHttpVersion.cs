using System.Net;

namespace Ghcp.Features.UpstreamDispatch;

/// <summary>
/// The HTTP version of the Copilot wire. <see cref="HttpClient.DefaultRequestVersion"/> and
/// <see cref="HttpClient.DefaultVersionPolicy"/> apply only to the client's convenience methods, so a request
/// built by hand carries these values itself.
/// </summary>
public static class CopilotHttpVersion
{
    public static Version Version => HttpVersion.Version20;

    public static HttpVersionPolicy VersionPolicy => HttpVersionPolicy.RequestVersionOrLower;

    public static void Apply(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Version = Version;
        request.VersionPolicy = VersionPolicy;
    }
}
