using System.Buffers;

namespace Ghcp.Features.GitHubTokenStore;

public static class GitHubAccountName
{
    public const string Default = "default";

    public const string ReservedM365 = "m365";

    private static readonly SearchValues<char> NameCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.-");

    public static bool TryNormalize(string raw, out string accountName, out string? error)
    {
        accountName = string.Empty;
        error = null;

        if (raw is null)
        {
            error = "Expected an account name containing only letters, numbers, dot, underscore, or hyphen, received null.";
            return false;
        }

        string trimmed = raw.Trim();
        if (!IsValidName(trimmed))
        {
            error = $"Expected an account name containing only letters, numbers, dot, underscore, or hyphen, received \"{raw}\".";
            return false;
        }

        if (string.Equals(trimmed, ReservedM365, StringComparison.Ordinal))
        {
            error = $"The account name \"{ReservedM365}\" is reserved for the Microsoft 365 gateway and cannot hold a GitHub credential.";
            return false;
        }

        accountName = trimmed;
        return true;
    }

    internal static bool IsValidName(string value)
    {
        ReadOnlySpan<char> span = value;
        if (span.Length > 0 && span[^1] == '\n')
        {
            span = span[..^1];
        }

        if (span.Length is < 1 or > 64 || !char.IsAsciiLetterOrDigit(span[0]))
        {
            return false;
        }

        for (int i = 1; i < span.Length; i++)
        {
            if (!NameCharacters.Contains(span[i]))
            {
                return false;
            }
        }

        return true;
    }
}
