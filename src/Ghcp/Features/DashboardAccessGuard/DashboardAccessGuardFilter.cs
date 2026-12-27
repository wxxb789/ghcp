using Ghcp.Kernel.LoopbackPeer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.DashboardAccessGuard;

/// <summary>
/// Method-independent dashboard access guard (0016a): loopback live peer, loopback request host,
/// Sec-Fetch-Site same-origin/none/absent and Origin equal to the request origin. Applies only
/// to registered dashboard routes through the endpoint filter.
/// </summary>
public sealed class DashboardAccessGuardFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;
        DashboardBaseHeaders.Apply(http.Response);

        if (!LoopbackPeer.IsLoopback(http.Connection.RemoteIpAddress))
        {
            await DashboardErrorResponses.WriteForbiddenAsync(http);
            return null;
        }

        string hostname = http.Request.Host.Host;
        if (!LoopbackPeer.IsLoopbackHostname(hostname))
        {
            await DashboardErrorResponses.WriteForbiddenAsync(http);
            return null;
        }

        if (http.Request.Headers.TryGetValue("sec-fetch-site", out StringValues fetchSiteValues))
        {
            string fetchSite = fetchSiteValues.ToString().Trim().ToLowerInvariant();
            if (fetchSite.Length > 0 && fetchSite is not ("same-origin" or "none"))
            {
                await DashboardErrorResponses.WriteForbiddenAsync(http);
                return null;
            }
        }

        if (http.Request.Headers.TryGetValue("origin", out StringValues originValues))
        {
            string origin = originValues.ToString();
            if (!string.Equals(origin, RequestOrigin(http.Request), StringComparison.Ordinal))
            {
                await DashboardErrorResponses.WriteForbiddenAsync(http);
                return null;
            }
        }

        return await next(context);
    }

    private static string RequestOrigin(HttpRequest request)
    {
        string scheme = request.Scheme.ToLowerInvariant();
        string host = request.Host.Host.ToLowerInvariant();
        int port = request.Host.Port ?? -1;
        bool defaultPort = (scheme == "http" && port == 80) || (scheme == "https" && port == 443);
        string hostPart = host.Contains(':', StringComparison.Ordinal) ? $"[{host.Trim('[', ']')}]" : host;
        return port < 0 || defaultPort ? $"{scheme}://{hostPart}" : $"{scheme}://{hostPart}:{port}";
    }
}
