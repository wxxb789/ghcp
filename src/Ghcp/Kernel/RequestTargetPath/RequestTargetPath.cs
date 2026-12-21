namespace Ghcp.Kernel.RequestTargetPath;

/// <summary>
/// Extracts the raw (still percent-encoded) request path from an HTTP request target: origin-form
/// (<c>/responses/resp_a%2Fb?x=1</c>) or absolute-form
/// (<c>http://host:port/responses/resp_a%2Fb</c>). Kestrel decodes the path differently between
/// request-target forms; keeping the raw path here preserves <c>%2F</c> as a single path segment.
/// </summary>
public static class RequestTargetPath
{
    public static string Extract(string? rawTarget, string fallbackPath)
    {
        if (string.IsNullOrEmpty(rawTarget))
        {
            return fallbackPath;
        }

        ReadOnlySpan<char> target = rawTarget.AsSpan();
        int end = target.IndexOfAny('?', '#');
        if (end >= 0)
        {
            target = target[..end];
        }

        if (target.IsEmpty)
        {
            return fallbackPath;
        }

        if (target[0] != '/')
        {
            int scheme = target.IndexOf("://", StringComparison.Ordinal);
            if (scheme <= 0)
            {
                return target.Length == 1 && target[0] == '*' ? "*" : fallbackPath;
            }

            ReadOnlySpan<char> afterAuthority = target[(scheme + 3)..];
            int slash = afterAuthority.IndexOf('/');
            target = slash >= 0 ? afterAuthority[slash..] : "/";
        }

        return target.ToString();
    }
}
