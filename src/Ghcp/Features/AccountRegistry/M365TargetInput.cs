using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRegistry;

/// <summary>Parsed dashboard payload for the M365 target mutations (register/configure).</summary>
public sealed record M365TargetInput
{
    public bool AccountSpecified { get; init; }

    public string? Account { get; init; }

    public string? Hostname { get; init; }

    public string? Endpoint { get; init; }

    public IReadOnlyList<string>? Endpoints { get; init; }

    public static M365TargetInput ForAccount(string? account) =>
        new() { AccountSpecified = true, Account = account };

    public static M365TargetInput ForHostname(string hostname) =>
        new() { Hostname = hostname };

    public static M365TargetInput ForEndpoint(string endpoint, IReadOnlyList<string>? endpoints = null) =>
        new() { Endpoint = endpoint, Endpoints = endpoints };

    internal M365TargetInput Parse()
    {
        string? hostname = Hostname is null ? null : AccountManagementValidation.ParseHostname(Hostname);
        string? endpoint = Endpoint is null
            ? null
            : ParseEndpoint(Endpoint);
        IReadOnlyList<string>? endpoints = null;
        if (Endpoints is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var parsed = new List<string>(Endpoints.Count);
            foreach (string raw in Endpoints)
            {
                string normalized = ParseEndpoint(raw);
                if (seen.Add(normalized))
                {
                    parsed.Add(normalized);
                }
            }

            endpoints = parsed;
        }

        return this with { Hostname = hostname, Endpoint = endpoint, Endpoints = endpoints };
    }

    private static string ParseEndpoint(string value)
    {
        try
        {
            return M365EndpointSchema.Parse(value).OriginalString;
        }
        catch (ConfigFieldException)
        {
            throw new AccountManagementException(AccountRegistry.InvalidM365TargetSettingsMessage, 400);
        }
    }
}
