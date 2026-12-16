using Ghcp.Kernel.LoopbackPeer;

namespace Ghcp.Features.LoopbackPeerGuard;

/// <summary>
/// ghc-proxy loopback-guard.ts: a live peer that is not loopback (or has no address) is refused
/// before the handler runs, whatever the bind. ghcp has no `live:false` case, so a null address is
/// non-loopback.
/// </summary>
public sealed class LoopbackPeerGuardFilter : IEndpointFilter
{
    public const string Message = "This endpoint is reachable from the local machine only.";

    private const string Body =
        """{"error":{"message":"This endpoint is reachable from the local machine only.","type":"invalid_request_error"}}""";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;

        if (LoopbackPeer.IsLoopback(http.Connection.RemoteIpAddress))
        {
            return await next(context);
        }

        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(Body, http.RequestAborted);
        return null;
    }
}
