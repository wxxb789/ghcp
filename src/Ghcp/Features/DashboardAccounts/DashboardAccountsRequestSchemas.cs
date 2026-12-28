using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardAccounts;

/// <summary>
/// Strict request-body validation matching the reference zod strict schemas
/// (<c>src/routes/dashboard/route.ts:282-355</c>): only the contract keys, required strings,
/// no extra properties, and a trimmed empty <c>gheDomain</c> omitted.
/// </summary>
public static class DashboardAccountsRequestSchemas
{
    public sealed record AddAccountBody(
        [property: JsonPropertyName("accountName")] string AccountName,
        [property: JsonPropertyName("hostname")] string Hostname,
        [property: JsonPropertyName("gheDomain")] string? GheDomain = null);

    public sealed record BootstrapRoutingBody(
        [property: JsonPropertyName("hostname")] string Hostname);

    public sealed record SetDefaultAccountBody(
        [property: JsonPropertyName("accountName")] string AccountName);

    public static bool TryParseAddAccount(byte[] payload, out AddAccountBody? body)
    {
        body = null;
        if (!TryParseStrictObject(payload, out Dictionary<string, JsonElement>? properties))
        {
            return false;
        }

        if (!TryRequiredString(properties!, "accountName", out string accountName)
            || !TryRequiredString(properties!, "hostname", out string hostname))
        {
            return false;
        }

        string? gheDomain = null;
        if (properties!.TryGetValue("gheDomain", out JsonElement gheElement))
        {
            if (!TryReadString(gheElement, out string rawGhe))
            {
                return false;
            }

            string trimmed = rawGhe.Trim();
            gheDomain = trimmed.Length == 0 ? null : trimmed;
        }

        if (properties.Keys.Any(key => key is not ("accountName" or "hostname" or "gheDomain")))
        {
            return false;
        }

        body = new AddAccountBody(accountName, hostname, gheDomain);
        return true;
    }

    public static bool TryParseBootstrapRouting(byte[] payload, out BootstrapRoutingBody? body)
    {
        body = null;
        if (!TryParseStrictObject(payload, out Dictionary<string, JsonElement>? properties)
            || properties!.Count != 1
            || !TryRequiredString(properties, "hostname", out string hostname))
        {
            return false;
        }

        body = new BootstrapRoutingBody(hostname);
        return true;
    }

    public static bool TryParseSetDefaultAccount(byte[] payload, out SetDefaultAccountBody? body)
    {
        body = null;
        if (!TryParseStrictObject(payload, out Dictionary<string, JsonElement>? properties)
            || properties!.Count != 1
            || !TryRequiredString(properties, "accountName", out string accountName))
        {
            return false;
        }

        body = new SetDefaultAccountBody(accountName);
        return true;
    }

    private static bool TryParseStrictObject(byte[] payload, out Dictionary<string, JsonElement>? properties)
    {
        properties = null;
        if (payload.Length == 0)
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!map.TryAdd(property.Name, property.Value.Clone()))
                {
                    return false;
                }
            }

            properties = map;
            return true;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryRequiredString(
        Dictionary<string, JsonElement> properties,
        string name,
        out string value)
    {
        value = string.Empty;
        return properties.TryGetValue(name, out JsonElement element)
            && TryReadString(element, out value);
    }

    private static bool TryReadString(JsonElement element, out string value)
    {
        value = string.Empty;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        try
        {
            string? text = element.GetString();
            if (text is null)
            {
                return false;
            }

            value = text;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
