using System.Text;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>Messages-wire subtree producers (canonical-ir.md section 5).</summary>
internal static class JsonRewriteMessagesProducers
{
    internal const string OutputFormatFactName = "messages.output_format";
    internal const string OutputConfigPresentFactName = "messages.output_config_present";

    public static JsonRewriteNode Produce(
        JsonSubtreeProducer producer,
        JsonRewriteNode node,
        JsonRewriteNode? parent,
        bool parentIsToolResultBlock,
        RequestFacts? facts) =>
        producer switch
        {
            JsonSubtreeProducer.MessagesOutputFormatToOutputConfig =>
                OutputFormatToOutputConfig(node, parent, facts),
            JsonSubtreeProducer.MessagesThinkingToAdaptive => ThinkingToAdaptive(node),
            JsonSubtreeProducer.MessagesSearchResultFlatten =>
                SearchResultFlatten(node, parent, parentIsToolResultBlock),
            _ => throw new NotSupportedException($"The subtree producer '{producer}' has no implementation."),
        };

    public static bool IsToolResultBlock(JsonRewriteNode? parent)
    {
        if (parent is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            return false;
        }

        JsonRewriteNode? type = parent.FindProperty("type");
        return type is not null
            && type.TryGetString(out string? typeText)
            && typeText is "tool_result" or "mcp_tool_result";
    }

    private static JsonRewriteNode OutputFormatToOutputConfig(
        JsonRewriteNode node,
        JsonRewriteNode? parent,
        RequestFacts? facts)
    {
        JsonRewriteNode? legacy = null;
        bool hasExistingConfig = false;
        if (parent is { Kind: JsonRewriteNodeKind.ObjectValue }
            && parent.FindProperty("output_format") is { } parentLegacy)
        {
            legacy = parentLegacy;
            hasExistingConfig = true;
        }
        else if (facts is not null
            && string.Equals(facts.GetValue(string.Empty, OutputConfigPresentFactName), "true", StringComparison.Ordinal))
        {
            hasExistingConfig = true;
            string? raw = facts.GetValue(string.Empty, OutputFormatFactName);
            if (raw is not null)
            {
                JsonRewriteParseResult parsed = JsonRewriteParser.Parse(
                    Encoding.UTF8.GetBytes(raw),
                    rejectDuplicateKeys: false);
                if (parsed.Success)
                {
                    legacy = parsed.Root;
                }
            }
        }

        if (hasExistingConfig)
        {
            if (node.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                return node;
            }

            var properties = new List<JsonRewriteProperty>(node.Properties!.Count + 1);
            bool formatSeen = false;
            foreach (JsonRewriteProperty property in node.Properties)
            {
                if (string.Equals(property.Name, "format", StringComparison.Ordinal))
                {
                    properties.Add(new JsonRewriteProperty("format", legacy ?? property.Value));
                    formatSeen = true;
                }
                else
                {
                    properties.Add(new JsonRewriteProperty(property.Name, property.Value));
                }
            }

            if (!formatSeen && legacy is not null)
            {
                properties.Add(new JsonRewriteProperty("format", legacy));
            }

            return JsonRewriteNode.NewObject(properties);
        }

        return JsonRewriteNode.NewObject([new JsonRewriteProperty("format", node)]);
    }

    private static JsonRewriteNode ThinkingToAdaptive(JsonRewriteNode node)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return node;
        }

        JsonRewriteNode? type = node.FindProperty("type");
        if (type is null || !type.TryGetString(out string? typeText) || !string.Equals(typeText, "enabled", StringComparison.Ordinal))
        {
            return node;
        }

        return JsonRewriteNode.NewObject([new JsonRewriteProperty("type", JsonRewriteNode.NewString("adaptive"))]);
    }

    private static JsonRewriteNode SearchResultFlatten(
        JsonRewriteNode node,
        JsonRewriteNode? parent,
        bool parentIsToolResultBlock)
    {
        bool isToolResult = parent is not null ? IsToolResultBlock(parent) : parentIsToolResultBlock;
        if (!isToolResult || node.Kind != JsonRewriteNodeKind.Array)
        {
            return node;
        }

        bool hasSearchResult = false;
        bool hasOther = false;
        foreach (JsonRewriteNode element in node.Elements!)
        {
            if (element.Kind == JsonRewriteNodeKind.ObjectValue
                && GetString(element, "type") == "search_result")
            {
                hasSearchResult = true;
            }
            else
            {
                hasOther = true;
            }
        }

        if (!hasSearchResult || !hasOther)
        {
            return node;
        }

        string text = StringifyToolResultContent(node.Elements!);
        return JsonRewriteNode.NewArray(
        [
            JsonRewriteNode.NewObject(
            [
                new JsonRewriteProperty("type", JsonRewriteNode.NewString("text")),
                new JsonRewriteProperty("text", JsonRewriteNode.NewString(text)),
            ]),
        ]);
    }

    private static string StringifyToolResultContent(List<JsonRewriteNode> content)
    {
        var parts = new List<string>(content.Count);
        foreach (JsonRewriteNode block in content)
        {
            string formatted = FormatBlock(block);
            if (formatted.Length > 0)
            {
                parts.Add(formatted);
            }
        }

        return string.Join("\n\n", parts);
    }

    private static string FormatBlock(JsonRewriteNode block)
    {
        if (block.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return string.Empty;
        }

        return GetString(block, "type") switch
        {
            "text" => GetString(block, "text"),
            "image" => $"[image omitted: {GetNestedString(block, "source", "media_type")}]",
            "search_result" => FormatSearchResult(block),
            "document" => FormatDocument(block),
            "tool_reference" => $"[tool reference: {GetString(block, "tool_name")}]",
            _ => string.Empty,
        };
    }

    private static string FormatSearchResult(JsonRewriteNode block)
    {
        var content = new List<string>();
        if (block.FindProperty("content") is { Kind: JsonRewriteNodeKind.Array } contentNode)
        {
            foreach (JsonRewriteNode part in contentNode.Elements!)
            {
                if (part.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    continue;
                }

                string trimmed = TrimJs(GetString(part, "text"));
                if (trimmed.Length > 0)
                {
                    content.Add(trimmed);
                }
            }
        }

        string joined = string.Join("\n", content);
        var lines = new List<string>(4)
        {
            "[search result]",
            $"Title: {GetString(block, "title")}",
            $"Source: {GetString(block, "source")}",
        };
        if (joined.Length > 0)
        {
            lines.Add($"Content:\n{joined}");
        }

        return string.Join("\n", lines);
    }

    private static string FormatDocument(JsonRewriteNode block)
    {
        JsonRewriteNode? source = block.FindProperty("source");
        if (source is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            return "[document]";
        }

        string? sourceType = GetStringOrNull(source, "type");
        if (sourceType == "text" && GetStringOrNull(source, "data") is { } textData)
        {
            return FormatDocumentText(textData);
        }

        if (sourceType == "content")
        {
            JsonRewriteNode? content = source.FindProperty("content");
            if (content is { Kind: JsonRewriteNodeKind.StringValue } && content.TryGetString(out string? contentString) && contentString is not null)
            {
                return FormatDocumentText(contentString);
            }

            if (content is { Kind: JsonRewriteNodeKind.Array })
            {
                var parts = new List<string>();
                foreach (JsonRewriteNode part in content.Elements!)
                {
                    if (part.Kind == JsonRewriteNodeKind.ObjectValue
                        && GetStringOrNull(part, "text") is { } partText)
                    {
                        string trimmed = TrimJs(partText);
                        if (trimmed.Length > 0)
                        {
                            parts.Add(trimmed);
                        }
                    }
                }

                return parts.Count > 0 ? "[document]\n" + string.Join("\n", parts) : "[document]";
            }
        }

        string reference = string.Empty;
        if (GetStringOrNull(source, "url") is { } url)
        {
            reference = $": {url}";
        }
        else if (GetStringOrNull(source, "file_id") is { } fileId)
        {
            reference = $": {fileId}";
        }
        else if (GetStringOrNull(source, "media_type") is { } mediaType)
        {
            reference = $": {mediaType}";
        }

        return $"[document{reference}]";
    }

    private static string FormatDocumentText(string text)
    {
        string trimmed = TrimJs(text);
        return trimmed.Length > 0 ? "[document]\n" + trimmed : "[document]";
    }

    private static string TrimJs(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        return SubagentMarkerText.TrimEndJs(SubagentMarkerText.TrimStartJs(text));
    }

    private static string GetString(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
        && text is not null
            ? text
            : string.Empty;

    private static string? GetStringOrNull(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;

    private static string GetNestedString(JsonRewriteNode node, string objectProperty, string property) =>
        node.FindProperty(objectProperty) is { Kind: JsonRewriteNodeKind.ObjectValue } nested
            ? GetString(nested, property)
            : string.Empty;
}
