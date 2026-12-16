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
        string trimmed = token.Trim();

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

        if (decoded.Length == 0 || !string.Equals(decoded, decoded.Trim(), StringComparison.Ordinal))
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
}
