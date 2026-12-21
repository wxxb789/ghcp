using System.Text;

namespace Ghcp.Features.GitHubTokenStore;

public static class GitHubTokenCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string EncodeCanonical(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        string trimmed = TrimEcmaScriptWhitespace(token);

        if (trimmed.Length == 0)
        {
            throw new GitHubTokenStoreException("Refusing to persist an empty GitHub token.");
        }

        return Convert.ToBase64String(StrictUtf8.GetBytes(trimmed));
    }

    public static string DecodeCanonical(string encoded, string accountName, string credentialsPath)
    {
        if (!TryDecodeCanonical(encoded, out string token))
        {
            throw new GitHubTokenStoreException(
                $"credentials.json at {credentialsPath} contains invalid Base64 for account \"{accountName}\". The file was left unchanged.");
        }

        return token;
    }

    public static bool TryDecodeCanonical(string? encoded, out string token)
    {
        token = string.Empty;

        if (string.IsNullOrEmpty(encoded) || !TryDecodeCanonicalBase64(encoded, out byte[] bytes, out int written))
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = StrictUtf8.GetString(bytes, 0, written);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (decoded.Length == 0 || !string.Equals(decoded, TrimEcmaScriptWhitespace(decoded), StringComparison.Ordinal))
        {
            return false;
        }

        token = decoded;
        return true;
    }

    internal static bool IsCanonicalBase64(string encoded) => TryDecodeCanonicalBase64(encoded, out _, out _);

    private static bool TryDecodeCanonicalBase64(string encoded, out byte[] buffer, out int written)
    {
        written = 0;
        if (encoded.Length % 4 != 0)
        {
            buffer = Array.Empty<byte>();
            return false;
        }

        buffer = new byte[encoded.Length / 4 * 3];
        return Convert.TryFromBase64String(encoded, buffer, out written)
            && string.Equals(Convert.ToBase64String(buffer, 0, written), encoded, StringComparison.Ordinal);
    }

    /// <summary>
    /// Matches ECMAScript String.prototype.trim() (WhiteSpace + LineTerminator):
    /// unlike .NET string.Trim(), U+FEFF (BOM) IS trimmed and U+0085 (NEL) is NOT trimmed.
    /// </summary>
    internal static string TrimEcmaScriptWhitespace(string value)
    {
        int start = 0;
        int end = value.Length - 1;

        while (start <= end && IsEcmaScriptWhiteSpace(value[start]))
        {
            start++;
        }

        while (end >= start && IsEcmaScriptWhiteSpace(value[end]))
        {
            end--;
        }

        if (start == 0 && end == value.Length - 1)
        {
            return value;
        }

        return start > end ? string.Empty : value[start..(end + 1)];
    }

    private static bool IsEcmaScriptWhiteSpace(char c) => c switch
    {
        '\u0009' or '\u000B' or '\u000C' or '\u0020' or '\u00A0' or '\uFEFF' => true,
        '\u000A' or '\u000D' or '\u2028' or '\u2029' => true,
        '\u1680' or (>= '\u2000' and <= '\u200A') or '\u202F' or '\u205F' or '\u3000' => true,
        _ => false,
    };
}
