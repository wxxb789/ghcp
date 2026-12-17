using System.Text.Json;
using Ghcp.Kernel.JsonText;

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
            if (!JsonText.TryReadName(property, out string name))
            {
                throw new ConfigFieldException("unrecognized key that is not valid UTF-16");
            }

            if (name is not ("baseHostname" or "defaultAccount" or "hostnames"))
            {
                throw new ConfigFieldException($"unrecognized key {DnsHostname.Quote(name)}");
            }
        }

        string baseHostname = NormalizeHostname(RequiredString(element, "baseHostname"));
        string defaultAccount = NormalizeAccount(RequiredString(element, "defaultAccount"));
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);

        JsonElement rawHostnames = ConfigJson.OptionalProperty(element, "hostnames");
        if (rawHostnames.ValueKind != JsonValueKind.Undefined)
        {
            if (rawHostnames.ValueKind != JsonValueKind.Object)
            {
                throw new ConfigFieldException("expected an object for hostnames");
            }

            foreach (JsonProperty entry in rawHostnames.EnumerateObject())
            {
                if (!JsonText.TryReadName(entry, out string rawHostname))
                {
                    throw new ConfigFieldException("a hostnames key is not valid UTF-16");
                }

                if (entry.Value.ValueKind != JsonValueKind.String)
                {
                    throw new ConfigFieldException($"expected a non-empty string for hostnames.{rawHostname}");
                }

                if (!JsonText.TryReadString(entry.Value, out string account))
                {
                    throw new ConfigFieldException($"the string for hostnames.{rawHostname} is not valid UTF-16");
                }

                if (account.Length == 0)
                {
                    throw new ConfigFieldException($"expected a non-empty string for hostnames.{rawHostname}");
                }

                string hostname = NormalizeHostname(rawHostname);
                if (string.Equals(hostname, baseHostname, StringComparison.Ordinal))
                {
                    throw new ConfigFieldException(
                        "accountRouting.hostnames must not repeat the base hostname " + DnsHostname.Quote(hostname) + ".");
                }

                if (!hostnames.TryAdd(hostname, NormalizeAccount(account)))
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
        JsonElement value = ConfigJson.OptionalProperty(element, name);
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new ConfigFieldException($"expected a string for {name}");
        }

        if (!JsonText.TryReadString(value, out string text))
        {
            throw new ConfigFieldException($"the string for {name} is not valid UTF-16");
        }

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
