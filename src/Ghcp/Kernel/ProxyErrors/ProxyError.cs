namespace Ghcp.Kernel.ProxyErrors;

public sealed record ProxyError(ProxyErrorKind Kind, int HttpStatus, string Message)
{
    public static ProxyError Internal(string message) => new(ProxyErrorKind.Internal, 500, message);

    public static ProxyError InvalidRequest(int status, string message) =>
        new(ProxyErrorKind.InvalidRequest, status, message);
}
