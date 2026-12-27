using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubEnterpriseDomain;

namespace Ghcp.Features.AccountRegistry;

/// <summary>
/// Reference validators (<c>src/accounts/persistence.ts:231-259</c>) mapping parse failures to the
/// exact 400 messages the dashboard account API exposes.
/// </summary>
public static class AccountManagementValidation
{
    public const string InvalidAccountNameMessage = "Invalid account name.";
    public const string InvalidHostnameMessage = "Invalid account hostname.";
    public const string InvalidGheDomainMessage = "Invalid GHE tenant.";
    public const string ReservedM365AddMessage =
        "The account name \"m365\" is reserved for the Microsoft 365 gateway.";
    public const string DedicatedHostnameBaseMessage =
        "A dedicated account hostname must differ from the base hostname.";

    public static string ParseAccountName(string value)
    {
        if (!AccountRoutingName.TryNormalize(value ?? string.Empty, out string normalized, out _))
        {
            throw new AccountManagementException(InvalidAccountNameMessage, 400);
        }

        return normalized;
    }

    public static string ParseHostname(string value)
    {
        if (!DnsHostname.TryNormalize(value ?? string.Empty, out string normalized, out _))
        {
            throw new AccountManagementException(InvalidHostnameMessage, 400);
        }

        return normalized;
    }

    public static string? ParseGheDomain(string? value)
    {
        if (value is null || value.Trim().Length == 0)
        {
            return null;
        }

        try
        {
            return GheDomainNormalizer.Normalize(value);
        }
        catch (GheDomainException)
        {
            throw new AccountManagementException(InvalidGheDomainMessage, 400);
        }
    }
}
