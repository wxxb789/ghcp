namespace Ghcp.Kernel.RequestLog;

/// <summary>Reference console-log sanitizers: caller request ids capped at 128 and account names at 64.</summary>
public static class RequestLogSanitizer
{
    public static string? SanitizeCallerRequestId(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        int length = Math.Min(value.Length, 128);
        char[]? buffer = null;
        for (int i = 0; i < length; i++)
        {
            char c = value[i];
            bool safe = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
                or '_' or '.' or ':' or '@' or '/' or '-';
            if (!safe)
            {
                buffer ??= value.ToCharArray(0, length);
                buffer[i] = '_';
            }
        }

        return buffer is null ? value[..length] : new string(buffer);
    }

    public static string SanitizeAccountName(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        int length = Math.Min(value.Length, 64);
        char[]? buffer = null;
        for (int i = 0; i < length; i++)
        {
            char c = value[i];
            bool safe = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
                or '_' or '.' or '-';
            if (!safe)
            {
                buffer ??= value.ToCharArray(0, length);
                buffer[i] = '_';
            }
        }

        return buffer is null ? value[..length] : new string(buffer);
    }
}
