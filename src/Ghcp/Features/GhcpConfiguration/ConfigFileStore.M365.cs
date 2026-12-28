using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ghcp.Features.GhcpConfiguration;

public sealed partial class ConfigFileStore
{
    /// <summary>
    /// Updates the typed known properties of the stored `m365` object in place, preserving every
    /// untouched known and unknown sub-key (delta <c>config-m365-merge</c>). A null update removes the
    /// top-level key. The merged object is validated before anything is written.
    /// </summary>
    public Task UpdateM365Async(
        M365ConfigUpdate? update,
        bool failOnReadError,
        CancellationToken cancellationToken) =>
        UpdateFieldAsync("m365", stored => MergeM365(stored, update), failOnReadError, cancellationToken);

    private static JsonObject? MergeM365(JsonElement? stored, M365ConfigUpdate? update)
    {
        if (update is null)
        {
            return null;
        }

        JsonObject merged = CreateSeed(stored);
        ApplyText(merged, "account", update.HasAccount, update.Account);
        ApplyText(merged, "upn", update.HasUpn, update.Upn);
        ApplyEndpoint(merged, update.HasEndpoint, update.Endpoint);
        ApplyEndpoints(merged, update.HasEndpoints, update.Endpoints);
        ApplyAuthBackends(merged, update.HasAuthBackends, update.AuthBackends);
        ValidateMerged(merged);
        return merged;
    }

    private static JsonObject CreateSeed(JsonElement? stored)
    {
        if (stored is null || stored.Value.ValueKind == JsonValueKind.Null)
        {
            return new JsonObject();
        }

        if (stored.Value.ValueKind != JsonValueKind.Object)
        {
            throw InvalidM365("expected an object for m365");
        }

        return JsonNode.Parse(stored.Value.GetRawText())?.AsObject()
            ?? throw InvalidM365("expected an object for m365");
    }

    private static void ApplyText(JsonObject merged, string name, bool specified, string? value)
    {
        if (!specified)
        {
            return;
        }

        if (value is null)
        {
            merged.Remove(name);
            return;
        }

        merged[name] = value;
    }

    private static void ApplyEndpoint(JsonObject merged, bool specified, Uri? endpoint)
    {
        if (!specified)
        {
            return;
        }

        if (endpoint is null)
        {
            merged.Remove("endpoint");
            return;
        }

        merged["endpoint"] = ValidateEndpoint(endpoint);
    }

    private static void ApplyEndpoints(JsonObject merged, bool specified, IReadOnlyList<Uri>? endpoints)
    {
        if (!specified)
        {
            return;
        }

        if (endpoints is null)
        {
            merged.Remove("endpoints");
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var array = new JsonArray();
        foreach (Uri endpoint in endpoints)
        {
            string value = ValidateEndpoint(endpoint);
            if (seen.Add(value))
            {
                array.Add((JsonNode)JsonValue.Create(value)!);
            }
        }

        merged["endpoints"] = array;
    }

    private static void ApplyAuthBackends(JsonObject merged, bool specified, IReadOnlyList<string>? authBackends)
    {
        if (!specified)
        {
            return;
        }

        if (authBackends is null)
        {
            merged.Remove("authBackends");
            return;
        }

        var array = new JsonArray();
        foreach (string backend in authBackends)
        {
            array.Add((JsonNode)JsonValue.Create(backend)!);
        }

        merged["authBackends"] = array;
    }

    private static string ValidateEndpoint(Uri endpoint)
    {
        if (!endpoint.IsAbsoluteUri)
        {
            throw InvalidM365("the endpoint URL is not absolute");
        }

        try
        {
            return M365EndpointSchema.Parse(endpoint.OriginalString).OriginalString;
        }
        catch (ConfigFieldException ex)
        {
            throw InvalidM365(ex.Message);
        }
    }

    private static void ValidateMerged(JsonObject merged)
    {
        using JsonDocument document = JsonDocument.Parse(merged.ToJsonString());
        try
        {
            GhcpConfigKeyRegistry.ParseM365(document.RootElement);
        }
        catch (ConfigFieldException ex)
        {
            throw InvalidM365(ex.Message);
        }
    }

    private static ConfigFieldException InvalidM365(string message) =>
        new("config.json m365 is invalid: " + message);
}
