using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>The Responses tool subtree producer (canonical-ir.md section 5, op 3).</summary>
internal static class JsonRewriteResponsesProducers
{
    internal const string ApplyPatchEnabledFact = "responses.apply_patch_enabled";

    internal const string ApplyPatchToolJson =
        """{"type":"function","name":"apply_patch","description":"Use the `apply_patch` tool to edit files","parameters":{"type":"object","properties":{"input":{"type":"string","description":"The entire contents of the apply_patch command"}},"required":["input"]},"strict":false}""";

    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "$schema",
        "$id",
        "id",
        "title",
        "format",
        "default",
        "example",
        "examples",
        "deprecated",
        "readOnly",
        "writeOnly",
        "contentEncoding",
        "contentMediaType",
    };

    private static readonly string[] AnnotationNames = [.. Annotations];

    private static readonly HashSet<string> NamedSchemaContainers = new(StringComparer.Ordinal)
    {
        "properties",
        "$defs",
        "definitions",
        "patternProperties",
        "dependentSchemas",
    };

    private static readonly HashSet<string> LiteralContainers = new(StringComparer.Ordinal)
    {
        "enum",
        "const",
    };

    public static JsonRewriteNode NormalizeTool(JsonRewriteNode node, RequestFacts? facts)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return node;
        }

        string? type = GetString(node, "type");
        bool applyPatchEnabled = facts is not null
            && string.Equals(facts.GetValue(string.Empty, ApplyPatchEnabledFact), "true", StringComparison.Ordinal);
        if (applyPatchEnabled && type == "custom" && GetString(node, "name") == "apply_patch")
        {
            return JsonRewriteNode.NewRaw(ApplyPatchToolJson);
        }

        if (type != "function")
        {
            return node;
        }

        JsonRewriteNode? strictNode = node.FindProperty("strict");
        bool strictNull = strictNode is { Kind: JsonRewriteNodeKind.Null };
        JsonRewriteNode? parameters = node.FindProperty("parameters");
        JsonRewriteNode? normalizedParameters = parameters;
        bool parametersChanged = false;
        if (parameters is { Kind: JsonRewriteNodeKind.ObjectValue or JsonRewriteNodeKind.Array })
        {
            (normalizedParameters, parametersChanged) = NormalizeSchema(parameters);
        }

        if (!parametersChanged && !strictNull)
        {
            return node;
        }

        var properties = new List<JsonRewriteProperty>(node.Properties!.Count);
        foreach (JsonRewriteProperty property in node.Properties)
        {
            if (string.Equals(property.Name, "strict", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(property.Name, "parameters", StringComparison.Ordinal) && parametersChanged)
            {
                properties.Add(new JsonRewriteProperty(property.Name, normalizedParameters!));
                continue;
            }

            properties.Add(new JsonRewriteProperty(property.Name, property.Value));
        }

        if (strictNode is not null && !strictNull)
        {
            properties.Add(new JsonRewriteProperty("strict", strictNode));
        }

        return JsonRewriteNode.NewObject(properties);
    }

    internal static bool ContainsSchemaAnnotations(JsonRewriteNode node, bool namedContainer = false)
    {
        if (node.Kind == JsonRewriteNodeKind.Array)
        {
            foreach (JsonRewriteNode element in node.Elements!)
            {
                if (ContainsSchemaAnnotations(element))
                {
                    return true;
                }
            }
        }
        else if (node.Kind == JsonRewriteNodeKind.ObjectValue)
        {
            foreach (JsonRewriteProperty property in node.Properties!)
            {
                if (namedContainer)
                {
                    if (ContainsSchemaAnnotations(property.Value))
                    {
                        return true;
                    }
                }
                else if (Annotations.Contains(property.Name)
                    || (!LiteralContainers.Contains(property.Name)
                        && ContainsSchemaAnnotations(property.Value, NamedSchemaContainers.Contains(property.Name))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The scoped annotation strip applied to one function tool's `parameters` (op 3's schema
    /// half), for the translated cell that builds its tool list instead of rewriting one.
    /// </summary>
    internal static JsonRewriteNode NormalizeParameters(JsonRewriteNode schema) => NormalizeSchema(schema).Node;

    /// <summary>
    /// True when any property name anywhere in the document is a schema annotation, i.e. when
    /// <see cref="NormalizeParameters"/> could remove something. Callers use the false answer to copy
    /// the schema verbatim instead of parsing it into a tree that normalization and serialization
    /// would allocate again (Goal 0023 phase B: a tool schema without annotations was the S6 encode's
    /// largest allocation).
    /// </summary>
    internal static bool ContainsSchemaAnnotation(ReadOnlySpan<byte> schema)
    {
        var reader = new Utf8JsonReader(schema, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = 1024,
        });

        try
        {
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                // ValueTextEquals transcodes the name and throws InvalidOperationException for an
                // escaped lone surrogate ("\ud800"), which a valid schema may carry. Escaped names
                // take the parsing path, whose string decode preserves unpaired surrogates verbatim.
                if (reader.ValueIsEscaped)
                {
                    return true;
                }

                foreach (string name in AnnotationNames)
                {
                    if (reader.ValueTextEquals(name))
                    {
                        return true;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Invalid schema JSON takes the parsing path so it keeps its existing failure behaviour.
            return true;
        }

        return false;
    }

    private static (JsonRewriteNode Node, bool Changed) NormalizeSchema(JsonRewriteNode node)
    {
        if (node.Kind == JsonRewriteNodeKind.Array)
        {
            List<JsonRewriteNode> elements = node.Elements!;
            var normalized = new List<JsonRewriteNode>(elements.Count);
            bool changed = false;
            foreach (JsonRewriteNode element in elements)
            {
                (JsonRewriteNode value, bool childChanged) = NormalizeSchema(element);
                normalized.Add(value);
                changed |= childChanged;
            }

            return changed ? (JsonRewriteNode.NewArray(normalized), true) : (node, false);
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return (node, false);
        }

        var properties = new List<JsonRewriteProperty>(node.Properties!.Count);
        bool objectChanged = false;
        foreach (JsonRewriteProperty property in node.Properties)
        {
            if (Annotations.Contains(property.Name))
            {
                objectChanged = true;
                continue;
            }

            if (NamedSchemaContainers.Contains(property.Name) && property.Value.Kind == JsonRewriteNodeKind.ObjectValue)
            {
                (JsonRewriteNode container, bool containerChanged) = NormalizeNamedContainer(property.Value);
                properties.Add(new JsonRewriteProperty(property.Name, container));
                objectChanged |= containerChanged;
                continue;
            }

            if (LiteralContainers.Contains(property.Name))
            {
                properties.Add(new JsonRewriteProperty(property.Name, property.Value));
                continue;
            }

            (JsonRewriteNode child, bool childChanged) = NormalizeSchema(property.Value);
            properties.Add(new JsonRewriteProperty(property.Name, child));
            objectChanged |= childChanged;
        }

        return objectChanged ? (JsonRewriteNode.NewObject(properties), true) : (node, false);
    }

    private static (JsonRewriteNode Node, bool Changed) NormalizeNamedContainer(JsonRewriteNode container)
    {
        var properties = new List<JsonRewriteProperty>(container.Properties!.Count);
        bool changed = false;
        foreach (JsonRewriteProperty property in container.Properties)
        {
            (JsonRewriteNode value, bool childChanged) = NormalizeSchema(property.Value);
            properties.Add(new JsonRewriteProperty(property.Name, value));
            changed |= childChanged;
        }

        return changed ? (JsonRewriteNode.NewObject(properties), true) : (container, false);
    }

    private static string? GetString(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;
}
