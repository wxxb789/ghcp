using Ghcp.Kernel.LoopbackPeer;

namespace Ghcp.Features.LoopbackCors;

/// <summary>Reference cors-policy pure rules: protected paths and loopback-only origin grants.</summary>
public static class LoopbackCorsPolicy
{
    public const string FallbackAllowMethods = "GET, POST, DELETE, OPTIONS";
    public const string FallbackAllowHeaders = "content-type, authorization, anthropic-version, x-api-key";
    public const string PreflightVary = "Origin, Access-Control-Request-Method, Access-Control-Request-Headers";
    public const string PreflightMaxAge = "600";

    public static bool IsProtectedPath(string? pathname)
    {
        if (string.IsNullOrEmpty(pathname))
        {
            return false;
        }

        string normalized = pathname.Length > 1 && pathname.EndsWith('/')
            ? pathname[..^1]
            : pathname;
        return normalized is "/dashboard" or "/token" or "/usage"
            || normalized.StartsWith("/dashboard/", StringComparison.Ordinal);
    }

    /// <summary>Returns the origin itself when it parses and its hostname is loopback.</summary>
    public static string? AllowedOrigin(string? origin)
    {
        if (string.IsNullOrEmpty(origin) || origin == "null")
        {
            return null;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        string hostname = uri.Host;
        return LoopbackPeer.IsLoopbackHostname(hostname) ? origin : null;
    }
}
