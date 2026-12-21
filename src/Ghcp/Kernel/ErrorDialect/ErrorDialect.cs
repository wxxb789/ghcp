using Microsoft.AspNetCore.Http;

namespace Ghcp.Kernel.ErrorDialect;

/// <summary>ghc-proxy `src/lib/error-dialect.ts`, shared by error encoders and route fallbacks.</summary>
public static class ErrorDialect
{
    public static ErrorDialectKind ForPath(PathString path) => ForPath(path.Value);

    public static ErrorDialectKind ForPath(string? path)
    {
        string value = path ?? string.Empty;
        string normalized = value.Length > 1 && value.EndsWith('/') ? value[..^1] : value;
        return normalized is "/v1/messages" or "/v1/messages/count_tokens"
            ? ErrorDialectKind.Anthropic
            : ErrorDialectKind.OpenAi;
    }
}
