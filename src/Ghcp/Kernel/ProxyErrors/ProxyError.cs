namespace Ghcp.Kernel.ProxyErrors;

public sealed record ProxyError(
    ProxyErrorKind Kind,
    int HttpStatus,
    string Message,
    string? Param = null,
    string? Code = null,
    IReadOnlyList<ProxyErrorDetail>? Details = null)
{
    public static ProxyError Internal(string message) => new(ProxyErrorKind.Internal, 500, message);

    public static ProxyError InvalidRequest(int status, string message) =>
        new(ProxyErrorKind.InvalidRequest, status, message);

    public static ProxyError Validation(string message, string param, IReadOnlyList<ProxyErrorDetail> details) =>
        new(ProxyErrorKind.InvalidRequest, 400, message, param, Code: null, Details: details);
}
