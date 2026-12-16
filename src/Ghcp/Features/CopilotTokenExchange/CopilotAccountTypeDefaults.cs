namespace Ghcp.Features.CopilotTokenExchange;

public static class CopilotAccountTypeDefaults
{
    public static CopilotAccountType ParseOrDefault(string? raw, Action<string>? onInvalidWarning)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return CopilotAccountType.Individual;
        }

        string normalized = raw.Trim().ToLowerInvariant();
        return normalized switch
        {
            "individual" => CopilotAccountType.Individual,
            "business" => CopilotAccountType.Business,
            "enterprise" => CopilotAccountType.Enterprise,
            _ => Fallback(raw, onInvalidWarning),
        };
    }

    public static Uri FallbackApiBase(CopilotAccountType accountType) =>
        accountType switch
        {
            CopilotAccountType.Individual => new Uri("https://api.githubcopilot.com/", UriKind.Absolute),
            CopilotAccountType.Business => new Uri("https://api.business.githubcopilot.com/", UriKind.Absolute),
            CopilotAccountType.Enterprise => new Uri("https://api.enterprise.githubcopilot.com/", UriKind.Absolute),
            _ => throw new ArgumentOutOfRangeException(nameof(accountType)),
        };

    private static CopilotAccountType Fallback(string raw, Action<string>? onInvalidWarning)
    {
        onInvalidWarning?.Invoke(
            $"Invalid account type \"{raw}\"; falling back to \"individual\".");
        return CopilotAccountType.Individual;
    }
}
