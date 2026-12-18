namespace Ghcp.Features.M365BrokerCredential;

public sealed record M365BrokerOptions(
    IReadOnlyList<string> AuthBackends,
    string? MscAuthAccount = null,
    string? Account = null,
    string? Upn = null)
{
    public static M365BrokerOptions Default { get; } = new(Array.AsReadOnly(["winrt", "msal"]));

    internal string? Selector => MscAuthAccount ?? Account ?? Upn;
    internal bool UsernameOnly => MscAuthAccount is null && Account is null && Upn is not null;

    public string? Validate()
    {
        if (AuthBackends.Count == 0)
        {
            return "--auth-backends must not be empty.";
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in AuthBackends)
        {
            if (name is not ("winrt" or "msal"))
            {
                return "--auth-backends accepts only winrt and msal, in lowercase and without whitespace.";
            }

            if (!seen.Add(name))
            {
                return $"--auth-backends contains duplicate backend '{name}'.";
            }
        }

        return null;
    }

    internal M365BrokerOptions Snapshot()
    {
        M365BrokerOptions snapshot = this with { AuthBackends = Array.AsReadOnly(AuthBackends.ToArray()) };
        string? error = snapshot.Validate();
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(AuthBackends));
        }

        return snapshot;
    }
}
