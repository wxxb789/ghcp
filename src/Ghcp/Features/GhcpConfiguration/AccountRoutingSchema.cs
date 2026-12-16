using System.Text.Json;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// The normalizing `accountRouting` schema of ghc-proxy's account-routing.ts:29-99:
/// strict object, non-empty baseHostname/defaultAccount, hostnames default {}.
/// </summary>
public static class AccountRoutingSchema
{
    public static AccountRoutingConfig Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new ConfigFieldException("expected an object");
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name is not ("baseHostname" or "defaultAccount" or "hostnames"))
            {
                throw new ConfigFieldException($"unrecognized key {DnsHostname.Quote(property.Name)}");
            }
        }

        string baseHostname = NormalizeHostname(RequiredString(element, "baseHostname"));
        string defaultAccount = NormalizeAccount(RequiredString(element, "defaultAccount"));
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);

        if (element.TryGetProperty("hostnames", out JsonElement rawHostnames))
        {
            if (rawHostnames.ValueKind != JsonValueKind.Object)
            {
                throw new ConfigFieldException("expected an object for hostnames");
            }

            foreach (JsonProperty entry in rawHostnames.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.String || entry.Value.GetString()!.Length == 0)
                {
                    throw new ConfigFieldException($"expected a non-empty string for hostnames.{entry.Name}");
                }

                string hostname = NormalizeHostname(entry.Name);
                if (string.Equals(hostname, baseHostname, StringComparison.Ordinal))
                {
                    throw new ConfigFieldException(
                        "accountRouting.hostnames must not repeat the base hostname " + DnsHostname.Quote(hostname) + ".");
                }

                if (!hostnames.TryAdd(hostname, NormalizeAccount(entry.Value.GetString()!)))
                {
                    throw new ConfigFieldException(
                        "accountRouting.hostnames contains multiple entries for the same DNS hostname "
                        + DnsHostname.Quote(hostname) + ".");
                }
            }
        }

        return new AccountRoutingConfig(baseHostname, defaultAccount, hostnames);
    }

    private static string RequiredString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            throw new ConfigFieldException($"expected a string for {name}");
        }

        string text = value.GetString()!;
        if (text.Length == 0)
        {
            throw new ConfigFieldException($"expected a non-empty string for {name}");
        }

        return text;
    }

    private static string NormalizeHostname(string value) => DnsHostname.Normalize(value);

    private static string NormalizeAccount(string value) =>
        AccountRoutingName.TryNormalize(value, out string normalized, out string? error)
            ? normalized
            : throw new ConfigFieldException(error!);
}
