using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.DashboardAccessGuard;

/// <summary>The five headers every dashboard response carries.</summary>
public static class DashboardBaseHeaders
{
    public static void Apply(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        Apply(response.Headers);
    }

    public static void Apply(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        headers.CacheControl = "no-store";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
    }
}
