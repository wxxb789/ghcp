using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.ResponsesEmulator;

/// <summary>Emulator-local error constructors (400 invalid_request_error and 404 invalid_request_error).</summary>
internal static class ResponsesEmulatorErrors
{
    public static ProxyErrorException InvalidRequest(string message, string? param = null, string? code = null) =>
        new(new ProxyError(ProxyErrorKind.InvalidRequest, 400, message, param, code));

    public static ProxyErrorException NotFound(string message) =>
        new(new ProxyError(ProxyErrorKind.LocalRefusal, 404, message));
}
