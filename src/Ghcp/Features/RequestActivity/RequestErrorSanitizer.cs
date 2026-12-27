using System.Text.Json;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.RequestActivity;

/// <summary>The reference allowlist sanitizers: stored errors never carry raw messages or URLs.</summary>
public static class RequestErrorSanitizer
{
    private static readonly HashSet<string> ErrorCategories = new(StringComparer.Ordinal)
    {
        "api_error",
        "auth_error",
        "authentication_error",
        "invalid_request_error",
        "not_found_error",
        "overloaded_error",
        "permission_error",
        "rate_limit_error",
        "server_error",
        "timeout_error",
        "translation_error",
        "unsupported_input",
        "upstream_error",
    };

    public static string SanitizeMethod(string? method)
    {
        if (string.IsNullOrEmpty(method) || method.Length > RequestActivityLimits.MaxMethodLength)
        {
            return "OTHER";
        }

        foreach (char c in method)
        {
            if (c is < 'A' or > 'Z')
            {
                return "OTHER";
            }
        }

        return method;
    }

    public static string SanitizeModelId(string? model)
    {
        if (string.IsNullOrEmpty(model) || model.Length > RequestActivityLimits.MaxModelIdLength)
        {
            return "invalid-model-id";
        }

        if (!IsAsciiLetterOrDigit(model[0]))
        {
            return "invalid-model-id";
        }

        for (int i = 1; i < model.Length; i++)
        {
            char c = model[i];
            if (!(IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '/' or '-'))
            {
                return "invalid-model-id";
            }
        }

        return model;
    }

    public static string SanitizeTag(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > RequestActivityLimits.MaxTagLength)
        {
            return "unknown";
        }

        if (!IsAsciiLetterOrDigit(value[0]))
        {
            return "unknown";
        }

        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (!(IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '-'))
            {
                return "unknown";
            }
        }

        return value;
    }

    public static string SanitizeStoredErrorSummary(string? summary) =>
        summary is not null && IsAcceptedSummary(summary) ? summary : "Unhandled proxy error";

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

    public static string SanitizeProxyError(Exception? error, ProxyError proxyError)
    {
        int status = proxyError.HttpStatus;
        if (status == 504 || proxyError.Kind == ProxyErrorKind.Timeout
            || (error is ProxyErrorException wrapped
                && (wrapped.Error.Kind == ProxyErrorKind.Timeout || wrapped.Error.HttpStatus == 504))
            || (error is not null && ProxyErrorMapping.IsTimeoutLike(error)))
        {
            return "Upstream timeout";
        }

        if (proxyError.Kind == ProxyErrorKind.NotFound)
        {
            return "Unknown endpoint";
        }

        if (proxyError.Kind == ProxyErrorKind.InvalidRequest && IsValidation(proxyError))
        {
            return "Request validation failed";
        }

        string? category = ReadSafeErrorCategory(error) ?? CategoryFor(proxyError.Kind, status);
        if (category is not null && (status >= 400 && status < 500 || proxyError.Kind == ProxyErrorKind.UpstreamError))
        {
            return $"HTTP {status} ({category})";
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

    public static bool IsErrorCategory(string? value) => value is not null && ErrorCategories.Contains(value);

    private static bool IsValidation(ProxyError error) =>
        string.Equals(error.Message, "Bad Request", StringComparison.Ordinal)
        || string.Equals(error.Message, "Invalid request payload", StringComparison.Ordinal)
        || error.Details is { Count: > 0 };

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

    private static bool IsAsciiLetterOrDigit(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';

    private static bool IsAcceptedSummary(string summary)
    {
        if (summary is "Unhandled proxy error" or "Upstream timeout"
            or "Request validation failed" or "Unknown endpoint")
        {
            return true;
        }

        int offset;
        if (summary.StartsWith("HTTP ", StringComparison.Ordinal))
        {
            offset = "HTTP ".Length;
        }
        else if (summary.StartsWith("Upstream HTTP ", StringComparison.Ordinal))
        {
            offset = "Upstream HTTP ".Length;
        }
        else
        {
            return false;
        }

        if (summary.Length <= offset + 2
            || summary[offset] is < '1' or > '5'
            || !char.IsAsciiDigit(summary[offset + 1])
            || !char.IsAsciiDigit(summary[offset + 2]))
        {
            return false;
        }

        int end = offset + 3;
        if (end == summary.Length)
        {
            return true;
        }

        if (summary[end] != ' ' || end + 1 >= summary.Length || summary[end + 1] != '(' || !summary.EndsWith(')'))
        {
            return false;
        }

        string category = summary[(end + 2)..^1];
        if (category.Length is < 1 or > RequestActivityLimits.MaxErrorCategoryLength)
        {
            return false;
        }

        foreach (char c in category)
        {
            if (!(IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}
