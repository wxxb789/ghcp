namespace Ghcp.Features.RequestActivity;

/// <summary>Reference classifyObservedEndpoint port: path-only allowlist with collapsed response ids.</summary>
public static class RequestEndpointClassifier
{
    private static readonly HashSet<string> KnownEndpoints = new(StringComparer.Ordinal)
    {
        "/",
        "/health",
        "/token",
        "/usage",
        "/models",
        "/v1/models",
        "/embeddings",
        "/v1/embeddings",
        "/images/generations",
        "/v1/images/generations",
        "/images/edits",
        "/v1/images/edits",
        "/decisions",
        "/v1/decisions",
        "/systemone",
        "/v1/systemone",
        "/chat/completions",
        "/v1/chat/completions",
        "/responses",
        "/v1/responses",
        "/responses/input_tokens",
        "/v1/responses/input_tokens",
        "/v1/messages",
        "/v1/messages/count_tokens",
    };

    public static string? Classify(string? rawUrl)
    {
        if (string.IsNullOrEmpty(rawUrl))
        {
            return "unmatched";
        }

        string path;
        try
        {
            path = new Uri(rawUrl, UriKind.Absolute).AbsolutePath;
        }
        catch (UriFormatException)
        {
            return "unmatched";
        }

        if (path == "/dashboard" || path.StartsWith("/dashboard/", StringComparison.Ordinal))
        {
            return null;
        }

        return NormalizePath(path);
    }

    private static string NormalizePath(string rawPath)
    {
        string path = rawPath.Length > 1 && rawPath.EndsWith('/') ? rawPath[..^1] : rawPath;
        if (KnownEndpoints.Contains(path))
        {
            return path;
        }

        string? v1 = path.StartsWith("/v1/responses/", StringComparison.Ordinal) ? "/v1" : null;
        if (!path.StartsWith("/responses/", StringComparison.Ordinal) && v1 is null)
        {
            return "unmatched";
        }

        string rest = v1 is null ? path["/responses/".Length..] : path["/v1/responses/".Length..];
        if (rest.Length == 0)
        {
            return "unmatched";
        }

        int slash = rest.IndexOf('/');
        if (slash < 0)
        {
            return $"{v1}/responses/:responseId";
        }

        return slash > 0 && string.Equals(rest[(slash + 1)..], "input_items", StringComparison.Ordinal)
            ? $"{v1}/responses/:responseId/input_items"
            : "unmatched";
    }
}
