using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Ghcp.Features.DebugCommand;
using Ghcp.Features.SelfcheckCommand;

namespace Ghcp.ContractExport;

/// <summary>Exports the two CLI JSON Schema snapshots from the source-generated STJ DTO contexts.</summary>
public static class CliContractSchemaExporter
{
    public const string SchemaDialect = "https://json-schema.org/draft/2020-12/schema";

    private static readonly (string FileName, Type RootType, JsonSerializerOptions Options)[] Entries =
    [
        ("debug.schema.json", typeof(DebugInfo), DebugInfoJsonContext.Default.Options),
        ("selfcheck.schema.json", typeof(SelfcheckResult), SelfcheckJsonContext.Default.Options),
    ];

    private static readonly JsonSerializerOptions FormatOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly HashSet<string> AlwaysOptional = ["credentialError", "gheDomain", "tokenCount", "error"];

    public static IReadOnlyList<(string FileName, byte[] Bytes)> ExportAll()
    {
        var results = new List<(string, byte[])>(Entries.Length);
        foreach ((string fileName, Type rootType, JsonSerializerOptions options) in Entries)
        {
            results.Add((fileName, Export(fileName, rootType, options)));
        }

        return results;
    }

    private static byte[] Export(string fileName, Type rootType, JsonSerializerOptions options)
    {
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = ApplyContractMetadata,
        };
        JsonNode schema = JsonSchemaExporter.GetJsonSchemaAsNode(options, rootType, exporterOptions)
            ?? throw new InvalidOperationException($"No schema generated for {rootType.Name}.");
        if (schema is not JsonObject exported)
        {
            throw new InvalidOperationException($"Schema for {rootType.Name} is not an object.");
        }

        PruneOptionalRequired(exported);
        ApplyStringEnums(exported);
        var root = new JsonObject
        {
            ["$schema"] = SchemaDialect,
            ["title"] = Path.GetFileNameWithoutExtension(fileName),
        };
        foreach (string key in exported.Select(static pair => pair.Key).ToList())
        {
            JsonNode? value = exported[key];
            exported.Remove(key);
            root[key] = value;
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
        if (schema is not JsonObject node)
        {
            return schema;
        }

        node["additionalProperties"] = false;
        if (context.PropertyInfo is { } property)
        {
            if (property.DeclaringType == typeof(DebugInfo.M365Backend) && property.Name == nameof(DebugInfo.M365Backend.Availability))
            {
                SetEnum(node, "ready", "installable", "unavailable");
            }
            else if (property.DeclaringType == typeof(DebugInfo.M365Install) && property.Name == nameof(DebugInfo.M365Install.Kind))
            {
                SetEnum(node, "notApplicable", "notInstalled", "installing", "installed", "failed");
            }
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

    /// <summary>The DTOs carry wire strings; the contract pins their closed vocabularies.</summary>
    private static void ApplyStringEnums(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["properties"] is JsonObject properties)
                {
                    if (properties["availability"] is JsonObject availability)
                    {
                        SetEnum(availability, "ready", "installable", "unavailable");
                    }

                    if (properties["kind"] is JsonObject kind)
                    {
                        SetEnum(kind, "notApplicable", "notInstalled", "installing", "installed", "failed");
                    }
                }

                foreach (KeyValuePair<string, JsonNode?> child in obj.ToList())
                {
                    ApplyStringEnums(child.Value);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    ApplyStringEnums(item);
                }

                break;
        }
    }

    /// <summary>Every nullable/omitted-when-null property is optional, whatever the exporter emitted.</summary>
    private static void PruneOptionalRequired(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["properties"] is JsonObject properties && obj["required"] is JsonArray required)
                {
                    var kept = new JsonArray();
                    foreach (JsonNode? item in required)
                    {
                        string? name = item is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null;
                        if (name is null || !(AlwaysOptional.Contains(name) && properties.ContainsKey(name)))
                        {
                            kept.Add(item?.DeepClone());
                        }
                    }

                    obj["required"] = kept;
                }

                foreach (KeyValuePair<string, JsonNode?> child in obj.ToList())
                {
                    if (child.Key != "required")
                    {
                        PruneOptionalRequired(child.Value);
                    }
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    PruneOptionalRequired(item);
                }

                break;
        }
    }
}
