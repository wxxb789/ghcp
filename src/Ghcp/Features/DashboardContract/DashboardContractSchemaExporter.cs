using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Ghcp.Features.DashboardAccounts;
using Ghcp.Features.DashboardModels;
using Ghcp.Features.DashboardOverview;
using Ghcp.Features.DashboardRefresh;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardContract;

/// <summary>
/// Exports the dashboard JSON Schema snapshots from the source-generated STJ contexts with
/// deterministic formatting and contract metadata (consts, enums, envelope required fields,
/// request bodies under the owning schema's <c>$defs</c>).
/// </summary>
public static class DashboardContractSchemaExporter
{
    public const string SchemaDialect = "https://json-schema.org/draft/2020-12/schema";
    public const string InvalidRequestErrorType = "invalid_request_error";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        TypeInfoResolver = DashboardContractJsonContext.Default,
    };

    private static readonly JsonSerializerOptions FormatOptions = new()
    {
        WriteIndented = true,
    };

    public static IReadOnlyList<(string FileName, byte[] Bytes)> ExportAll()
    {
        var results = new List<(string FileName, byte[] Bytes)>(DashboardContractCatalog.Entries.Count);
        foreach (DashboardContractEntry entry in DashboardContractCatalog.Entries)
        {
            results.Add((entry.FileName, Export(entry)));
        }

        return results;
    }

    public static byte[] Export(DashboardContractEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = ApplyContractMetadata,
        };
        JsonNode schema = JsonSchemaExporter.GetJsonSchemaAsNode(
            SerializerOptions,
            entry.RootType,
            exporterOptions)
            ?? throw new InvalidOperationException($"No schema generated for {entry.RootType.Name}.");
        if (schema is not JsonObject exported)
        {
            throw new InvalidOperationException($"Schema for {entry.RootType.Name} is not an object.");
        }

        var root = new JsonObject
        {
            ["$schema"] = SchemaDialect,
            ["title"] = Path.GetFileNameWithoutExtension(entry.FileName),
        };
        foreach (string key in exported.Select(static pair => pair.Key).ToList())
        {
            JsonNode? value = exported[key];
            exported.Remove(key);
            root[key] = value;
        }

        if (entry.RequiresEnvelope)
        {
            EnsureRequired(root, "schemaVersion", "generatedAt");
        }

        if (entry.RequestBodyTypes.Count > 0)
        {
            var definitions = new JsonObject();
            foreach (Type bodyType in entry.RequestBodyTypes)
            {
                JsonNode bodySchema = JsonSchemaExporter.GetJsonSchemaAsNode(
                    SerializerOptions,
                    bodyType,
                    exporterOptions)
                    ?? throw new InvalidOperationException($"No schema generated for {bodyType.Name}.");
                definitions[bodyType.Name] = bodySchema;
            }

            root["$defs"] = definitions;
        }

        string text = root.ToJsonString(FormatOptions);
        if (text.Contains("\r\n", StringComparison.Ordinal))
        {
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        if (!text.EndsWith('\n'))
        {
            text += "\n";
        }

        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
    }

    private static JsonNode ApplyContractMetadata(JsonSchemaExporterContext context, JsonNode schema)
    {
        if (context.PropertyInfo is not { } property || schema is not JsonObject node)
        {
            return schema;
        }

        Type? declaring = property.DeclaringType;
        string name = property.Name;
        if (declaring == typeof(DashboardEnvelope) && name == "schemaVersion")
        {
            node["const"] = 1;
        }
        else if (declaring == typeof(DashboardError) && name == "type")
        {
            node["const"] = InvalidRequestErrorType;
        }
        else if (declaring == typeof(DashboardQuota) && name == "status")
        {
            SetEnum(node, "ok", "stale", "unavailable", "not_applicable");
        }
        else if (declaring == typeof(DashboardGithubHealth) && name == "status")
        {
            SetEnum(node, "ok", "unknown", "missing", "not_applicable");
        }
        else if (declaring == typeof(DashboardCopilotHealth) && name == "status")
        {
            SetEnum(node, "ok", "degraded", "missing");
        }
        else if (declaring == typeof(DashboardOverviewResponse) && name == "status")
        {
            SetEnum(node, "ok", "degraded");
        }
        else if (declaring == typeof(DashboardMetadataStatus) && name == "status")
        {
            SetEnum(node, "ok", "stale", "unavailable", "not_applicable");
        }
        else if (declaring == typeof(MetadataRefreshResponse) && name == "status")
        {
            SetEnum(node, "ok", "partial", "unavailable");
        }
        else if (declaring == typeof(AccountAuthenticationSession) && name == "state")
        {
            SetEnum(node, "pending", "succeeded", "failed");
        }
        else if (name == "upstream"
            && declaring is not null
            && (declaring == typeof(DashboardOverviewAuth)
                || declaring == typeof(DashboardAccount)
                || declaring == typeof(DashboardSelectedTarget)
                || declaring == typeof(DashboardTargetProjection)))
        {
            SetEnum(node, "github", "m365");
        }

        return schema;
    }

    private static void SetEnum(JsonObject node, params string[] values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add((JsonNode)JsonValue.Create(value)!);
        }

        node["enum"] = array;
    }

    private static void EnsureRequired(JsonObject root, params string[] names)
    {
        JsonArray required;
        if (root["required"] is JsonArray existing)
        {
            required = existing;
        }
        else
        {
            required = [];
            root["required"] = required;
        }

        foreach (string name in names)
        {
            bool present = required.Any(item =>
                item is JsonValue value && value.TryGetValue(out string? text)
                && string.Equals(text, name, StringComparison.Ordinal));
            if (!present)
            {
                required.Add((JsonNode)JsonValue.Create(name)!);
            }
        }
    }
}
