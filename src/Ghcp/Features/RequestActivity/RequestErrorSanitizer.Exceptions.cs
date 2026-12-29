using System.Text.Json;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.RequestActivity;

/// <summary>
/// The exception-shaped half of the allowlist sanitizer. It reaches the host's upstream failure and
/// proxy error types, so the benchmark project compiles the shape-only aspect and never this one.
/// </summary>
public static partial class RequestErrorSanitizer
{
    public static string SanitizeObservedError(Exception? error, string code, int status)
    {
        if (status == 504
            || (error is ProxyErrorException proxyError
                && (proxyError.Error.Kind == ProxyErrorKind.Timeout || proxyError.Error.HttpStatus == 504))
            || (error is not null && ProxyErrorMapping.IsTimeoutLike(error)))
        {
            return "Upstream timeout";
        }

        if (string.Equals(code, "NOT_FOUND", StringComparison.Ordinal))
        {
            return "Unknown endpoint";
        }

        if (string.Equals(code, "VALIDATION", StringComparison.Ordinal)
            || string.Equals(code, "PARSE", StringComparison.Ordinal))
        {
            return "Request validation failed";
        }

        string? category = ReadSafeErrorCategory(error);
        if (string.Equals(code, "HTTP", StringComparison.Ordinal) || (status >= 400 && status < 500))
        {
            return category is null ? $"HTTP {status}" : $"HTTP {status} ({category})";
        }

        return "Unhandled proxy error";
    }

    public static string? ReadSafeErrorCategory(Exception? error)
    {
        if (error is null)
        {
            return null;
        }

        if (error is UpstreamFailureException failure)
        {
            return ReadBodyCategory(failure.Body);
        }

        if (error is ProxyErrorException proxyErrorException)
        {
            return CategoryFromProxyError(proxyErrorException.Error);
        }

        return null;
    }

    private static string? CategoryFor(ProxyErrorKind kind, int status) => kind switch
    {
        ProxyErrorKind.UpstreamError => status switch
        {
            429 => "rate_limit_error",
            529 => "overloaded_error",
            _ => "upstream_error",
        },
        ProxyErrorKind.LocalCapacity => status switch
        {
            429 => "rate_limit_error",
            529 => "overloaded_error",
            _ => "timeout_error",
        },
        ProxyErrorKind.RateLimited => "rate_limit_error",
        ProxyErrorKind.InvalidRequest => "invalid_request_error",
        ProxyErrorKind.LocalRefusal or ProxyErrorKind.MisdirectedHost => "invalid_request_error",
        ProxyErrorKind.TranslationFailure => "translation_error",
        _ => null,
    };

    private static string? CategoryFromProxyError(ProxyError error)
    {
        if (error.Code is not null && ErrorCategories.Contains(error.Code))
        {
            return error.Code;
        }

        return CategoryFor(error.Kind, error.HttpStatus);
    }

    private static string? ReadBodyCategory(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("error", out JsonElement nested))
            {
                return TryReadCategory(root, out string? topType, "type") ? topType : null;
            }

            if (nested.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (TryReadCategory(nested, out string? code))
            {
                return code;
            }

            return TryReadCategory(nested, out string? type, "type") ? type : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryReadCategory(JsonElement element, out string? category, string property = "code")
    {
        category = null;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = value.GetString();
        if (!IsErrorCategory(text))
        {
            return false;
        }

        category = text;
        return true;
    }
}
