namespace Ghcp.Kernel.ProxyErrors;

public sealed record ProxyError(ProxyErrorKind Kind, int HttpStatus, string Message)
{
    public static ProxyError Internal(string message) => new(ProxyErrorKind.Internal, 500, message);
}
