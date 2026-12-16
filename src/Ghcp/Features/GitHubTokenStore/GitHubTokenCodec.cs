using System.Text;
using System.Text.RegularExpressions;

namespace Ghcp.Features.GitHubTokenStore;

public static partial class GitHubTokenCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [GeneratedRegex("\\A(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Base64Pattern();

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

        if (string.IsNullOrEmpty(encoded) || !Base64Pattern().IsMatch(encoded))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return false;
        }

        string decoded;
        try
        {
            decoded = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (decoded.Length == 0 || !string.Equals(decoded, TrimEcmaScriptWhitespace(decoded), StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.Equals(Convert.ToBase64String(StrictUtf8.GetBytes(decoded)), encoded, StringComparison.Ordinal))
        {
            return false;
        }

        token = decoded;
        return true;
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
        // WhiteSpace: TAB, VT, FF, SP, NBSP, ZWNBSP (BOM), plus Unicode Space_Separator (Zs)
        '\u0009' or '\u000B' or '\u000C' or '\u0020' or '\u00A0' or '\uFEFF' => true,
        // LineTerminator: LF, CR, LS, PS
        '\u000A' or '\u000D' or '\u2028' or '\u2029' => true,
        // Other Space_Separator (Zs): OGHAM SPACE MARK, EN QUAD..HAIR SPACE, NNBSP, MMSP, IDEOGRAPHIC SPACE
        '\u1680' or (>= '\u2000' and <= '\u200A') or '\u202F' or '\u205F' or '\u3000' => true,
        _ => false,
    };
}
