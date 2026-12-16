using System.Text.RegularExpressions;

namespace Ghcp.Features.GitHubTokenStore;

public static partial class GitHubAccountName
{
    public const string Default = "default";

    public const string ReservedM365 = "m365";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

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
        if (!Pattern().IsMatch(trimmed))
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
}
