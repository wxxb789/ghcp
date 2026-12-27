using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// Reads the encoded Messages -&gt; Responses body back for the root-key facts, the model and the
/// compaction slice (no marker or unresolvable items exist in an encoded body).
/// </summary>
public static class CopilotResponsesTranslatedScan
{
    public static CopilotResponsesTranslatedScanResult Scan(ReadOnlyMemory<byte> body)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);
        if (!parsed.Success || parsed.Root is not { Kind: JsonRewriteNodeKind.ObjectValue } root)
        {
            throw new InvalidOperationException("The encoded Responses request is not a JSON object.");
        }

        var rootKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonRewriteProperty property in root.Properties!)
        {
            rootKeys.Add(property.Name);
        }

        var compactionFacts = new RequestFacts();
        int compactionRemoved = 0;
        int phaseCountAfterCompaction = 0;
        bool visionAfterCompaction = false;
        JsonRewriteNode? input = root.FindProperty("input");
        if (input is { Kind: JsonRewriteNodeKind.Array })
        {
            List<JsonRewriteNode> items = input.Elements!;
            int keepFrom = 0;
            for (int index = items.Count - 1; index >= 0; index--)
            {
                if (items[index] is { Kind: JsonRewriteNodeKind.ObjectValue } item
                    && GetString(item, "type") == "compaction")
                {
                    keepFrom = index;
                    break;
                }
            }

            for (int index = 0; index < keepFrom; index++)
            {
                compactionFacts.MarkArrayElementRemoved(
                    "input",
                    JsonPatchPredicate.ResponsesBeforeLatestCompaction,
                    index);
            }

            compactionRemoved = keepFrom;
            for (int index = keepFrom; index < items.Count; index++)
            {
                JsonRewriteNode item = items[index];
                if (!visionAfterCompaction && ContainsVision(item))
                {
                    visionAfterCompaction = true;
                }

                if (item.Kind != JsonRewriteNodeKind.ObjectValue || item.FindProperty("phase") is null)
                {
                    continue;
                }

                JsonRewriteNode? type = item.FindProperty("type");
                if (type is null || GetString(item, "type") == "message")
                {
                    phaseCountAfterCompaction++;
                }
            }
        }

        return new CopilotResponsesTranslatedScanResult(
            GetString(root, "model") ?? string.Empty,
            rootKeys,
            compactionFacts,
            compactionRemoved,
            phaseCountAfterCompaction,
            visionAfterCompaction);
    }

    private static bool ContainsVision(JsonRewriteNode node)
    {
        if (node.Kind == JsonRewriteNodeKind.Array)
        {
            return node.Elements!.Any(ContainsVision);
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        if (GetString(node, "type") == "input_image")
        {
            return true;
        }

        return node.FindProperty("content") is { Kind: JsonRewriteNodeKind.Array } content
            && content.Elements!.Any(ContainsVision);
    }

    private static string? GetString(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;
}
