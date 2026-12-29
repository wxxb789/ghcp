namespace Ghcp.Features.RequestActivity;

/// <summary>The reference allowlist sanitizers: stored errors never carry raw messages or URLs.</summary>
public static partial class RequestErrorSanitizer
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

    public static bool IsErrorCategory(string? value) => value is not null && ErrorCategories.Contains(value);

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
