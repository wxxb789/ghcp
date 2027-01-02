using System.Collections;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>One pass over a validated Responses document collecting every plan fact and mark.</summary>
public static class OpenAiResponsesRequestScanner
{
    public static OpenAiResponsesRequestFacts Scan(
        ReadOnlyMemory<byte> body,
        JsonRewriteNode root,
        bool hadBom,
        bool inputTokensMode,
        bool useFunctionApplyPatch)
    {
        var genericFacts = new RequestFacts();
        SubagentMarkerPayload? marker = null;
        bool instructionsEmptied = false;
        JsonRewriteNode? instructions = root.FindProperty("instructions");
        if (instructions is { Kind: JsonRewriteNodeKind.StringValue })
        {
            instructionsEmptied = StripsToEmpty(instructions, ref marker, out _);
        }

        bool inputStringEmptied = false;
        var markerSurvivors = new List<(JsonRewriteNode Node, int SourceIndex)>();
        Dictionary<int, HashSet<int>>? removedContentParts = null;
        var markerRemovals = new List<(string Path, int Index)>();
        JsonRewriteNode? input = root.FindProperty("input");
        if (input is { Kind: JsonRewriteNodeKind.StringValue })
        {
            inputStringEmptied = StripsToEmpty(input, ref marker, out _);
        }
        else if (input is { Kind: JsonRewriteNodeKind.Array })
        {
            // The rewrite trusts these marks over the element bytes for `input` and every content
            // array below it, so an element the client sent empty is never removed.
            genericFacts.ResponsesInputScanned = true;
            for (int itemIndex = 0; itemIndex < input.Elements!.Count; itemIndex++)
            {
                JsonRewriteNode item = input.Elements[itemIndex];
                if (!IsType(item, "message"))
                {
                    markerSurvivors.Add((item, itemIndex));
                    continue;
                }

                JsonRewriteNode? content = item.FindProperty("content");
                if (content is { Kind: JsonRewriteNodeKind.StringValue })
                {
                    bool emptied = StripsToEmpty(content, ref marker, out bool changed);
                    if (changed)
                    {
                        genericFacts.MarkPath(
                            $"input[{itemIndex}].content",
                            JsonPatchPredicate.ResponsesMarkerString);
                    }

                    if (emptied)
                    {
                        markerRemovals.Add(("input", itemIndex));
                    }
                    else
                    {
                        markerSurvivors.Add((item, itemIndex));
                    }

                    continue;
                }

                if (content is { Kind: JsonRewriteNodeKind.Array })
                {
                    int partSurvivors = 0;
                    for (int partIndex = 0; partIndex < content.Elements!.Count; partIndex++)
                    {
                        JsonRewriteNode part = content.Elements[partIndex];
                        if ((IsType(part, "input_text") || IsType(part, "output_text"))
                            && part.FindProperty("text") is { Kind: JsonRewriteNodeKind.StringValue } textNode)
                        {
                            bool emptied = StripsToEmpty(textNode, ref marker, out bool changed);
                            if (changed)
                            {
                                genericFacts.MarkPath(
                                    $"input[{itemIndex}].content[{partIndex}].text",
                                    JsonPatchPredicate.ResponsesMarkerString);
                            }

                            if (emptied)
                            {
                                markerRemovals.Add(($"input[{itemIndex}].content", partIndex));
                                removedContentParts ??= [];
                                if (!removedContentParts.TryGetValue(itemIndex, out HashSet<int>? removedParts))
                                {
                                    removedParts = [];
                                    removedContentParts[itemIndex] = removedParts;
                                }

                                removedParts.Add(partIndex);
                            }
                            else
                            {
                                partSurvivors++;
                            }

                            continue;
                        }

                        partSurvivors++;
                    }

                    if (partSurvivors == 0)
                    {
                        markerRemovals.Add(("input", itemIndex));
                    }
                    else
                    {
                        markerSurvivors.Add((item, itemIndex));
                    }

                    continue;
                }

                markerSurvivors.Add((item, itemIndex));
            }
        }

        List<(JsonRewriteNode Node, int SourceIndex)> finalItems = ApplyItemFilter(
            markerSurvivors,
            genericFacts,
            out int filteredCount);
        bool remoteImageHit = finalItems.Any(entry => ItemContainsRemoteImage(entry.Node, entry.SourceIndex, removedContentParts));
        bool hasAgentInitiator = ComputeHasAgentInitiator(finalItems);
        int phaseCount = CountPhaseItems(finalItems, 0);
        int compactionKeepFrom = FindLatestCompactionIndex(finalItems);
        int compactionRemovedCount = 0;
        if (compactionKeepFrom > 0)
        {
            for (int index = 0; index < compactionKeepFrom; index++)
            {
                genericFacts.MarkArrayElementRemoved(
                    "input",
                    JsonPatchPredicate.ResponsesBeforeLatestCompaction,
                    finalItems[index].SourceIndex);
            }

            compactionRemovedCount = compactionKeepFrom;
        }

        bool vision = AnyItemContainsVision(finalItems, 0, removedContentParts);
        bool visionAfterCompaction = AnyItemContainsVision(finalItems, compactionKeepFrom, removedContentParts);
        int phaseCountAfterCompaction = CountPhaseItems(finalItems, compactionKeepFrom);

        var rootKeys = new HashSet<string>(StringComparer.Ordinal);
        if (root.Kind == JsonRewriteNodeKind.ObjectValue)
        {
            foreach (JsonRewriteProperty property in root.Properties!)
            {
                rootKeys.Add(property.Name);
            }
        }

        bool temperaturePresent = root.FindProperty("temperature") is not null;
        bool topPPresent = root.FindProperty("top_p") is not null;
        double? maxOutputTokens = root.FindProperty("max_output_tokens") is { Kind: JsonRewriteNodeKind.Number } maxNode
            && maxNode.TryGetNumber(out double maxValue)
                ? maxValue
                : null;
        string? reasoningEffort = null;
        bool reasoningEffortRequested = false;
        bool generateSummaryPresent = false;
        bool summaryNonNull = false;
        if (root.FindProperty("reasoning") is { Kind: JsonRewriteNodeKind.ObjectValue } reasoning)
        {
            generateSummaryPresent = reasoning.FindProperty("generate_summary") is not null;
            JsonRewriteNode? summary = reasoning.FindProperty("summary");
            summaryNonNull = summary is not null && summary.Kind != JsonRewriteNodeKind.Null;
            if (reasoning.FindProperty("effort") is { } effortNode)
            {
                if (effortNode.Kind == JsonRewriteNodeKind.StringValue)
                {
                    _ = effortNode.TryGetString(out reasoningEffort);
                }

                reasoningEffortRequested = reasoningEffort != "none";
            }
        }

        bool promptCacheRetentionPresent = root.FindProperty("prompt_cache_retention") is not null;
        bool promptPropertyPresent = root.FindProperty("prompt") is not null;
        bool promptNonNull = root.FindProperty("prompt") is { Kind: not JsonRewriteNodeKind.Null };
        JsonRewriteNode? tools = root.FindProperty("tools");
        int mcpConnectorIndex = FindMcpConnectorIndex(tools);

        int applyPatchCount = 0;
        int functionSchemaCount = 0;
        if (tools is { Kind: JsonRewriteNodeKind.Array })
        {
            List<JsonRewriteNode> elements = tools.Elements!;
            for (int index = 0; index < elements.Count; index++)
            {
                JsonRewriteNode tool = elements[index];
                if (tool.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    continue;
                }

                if (useFunctionApplyPatch && IsType(tool, "custom") && HasString(tool, "name", "apply_patch"))
                {
                    (genericFacts.ResponsesToolNormalization ??= new BitArray(elements.Count))[index] = true;
                    applyPatchCount++;
                    continue;
                }

                if (!IsType(tool, "function"))
                {
                    continue;
                }

                if (tool.FindProperty("strict") is { Kind: JsonRewriteNodeKind.Null }
                    || (tool.FindProperty("parameters") is { } parameters
                        && JsonRewriteResponsesProducers.ContainsSchemaAnnotations(parameters)))
                {
                    (genericFacts.ResponsesToolNormalization ??= new BitArray(elements.Count))[index] = true;
                    functionSchemaCount++;
                }
            }
        }

        if (useFunctionApplyPatch)
        {
            genericFacts.SetValue(string.Empty, JsonRewriteResponsesProducers.ApplyPatchEnabledFact, "true");
        }

        foreach ((string path, int index) in markerRemovals)
        {
            genericFacts.MarkArrayElementRemoved(path, JsonPatchPredicate.SubagentMarkerEmptied, index);
        }

        bool streamTrue = root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.True };
        bool streamNull = root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.Null };
        bool storeChanged = root.FindProperty("store") is not { Kind: JsonRewriteNodeKind.False };
        JsonRewriteNode? format = root.FindProperty("text")?.FindProperty("format");

        return new OpenAiResponsesRequestFacts
        {
            Body = body,
            Root = root,
            Model = GetString(root, "model") ?? string.Empty,
            HadBom = hadBom,
            InputTokensMode = inputTokensMode,
            UseFunctionApplyPatch = useFunctionApplyPatch,
            GenericFacts = genericFacts,
            Marker = marker,
            StreamTrue = streamTrue,
            HasTools = tools is { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 },
            ParallelToolCalls = root.FindProperty("parallel_tool_calls") is { Kind: JsonRewriteNodeKind.True },
            FallbackVision = JsonVisionContent.Contains(input),
            ReasoningEffortRequested = reasoningEffortRequested,
            StructuredOutputRequested = format?.FindProperty("type") is not null && !HasString(format, "type", "text"),
            JsonObjectFormat = HasString(format, "type", "json_object"),
            StreamNull = streamNull,
            StoreChanged = storeChanged,
            InstructionsEmptied = instructionsEmptied,
            InputStringEmptied = inputStringEmptied,
            InputItemFilteredCount = filteredCount,
            RemoteImageHit = remoteImageHit,
            HasAgentInitiator = hasAgentInitiator,
            Vision = vision,
            VisionAfterCompaction = visionAfterCompaction,
            PhaseCount = phaseCount,
            PhaseCountAfterCompaction = phaseCountAfterCompaction,
            CompactionRemovedCount = compactionRemovedCount,
            RootKeys = rootKeys,
            TemperaturePresent = temperaturePresent,
            TopPPresent = topPPresent,
            MaxOutputTokens = maxOutputTokens,
            ReasoningEffort = reasoningEffort,
            ApplyPatchCount = applyPatchCount,
            FunctionSchemaNormalizedCount = functionSchemaCount,
            GenerateSummaryPresent = generateSummaryPresent,
            SummaryNonNull = summaryNonNull,
            PromptCacheRetentionPresent = promptCacheRetentionPresent,
            PromptPropertyPresent = promptPropertyPresent,
            PromptNonNull = promptNonNull,
            McpConnectorIndex = mcpConnectorIndex,
        };
    }

    private static List<(JsonRewriteNode Node, int SourceIndex)> ApplyItemFilter(
        List<(JsonRewriteNode Node, int SourceIndex)> items,
        RequestFacts genericFacts,
        out int filtered)
    {
        var callIds = new HashSet<string>(StringComparer.Ordinal);
        foreach ((JsonRewriteNode item, _) in items)
        {
            if (item.Kind == JsonRewriteNodeKind.ObjectValue
                && IsType(item, "function_call")
                && GetString(item, "call_id") is { } callId)
            {
                callIds.Add(callId);
            }
        }

        var kept = new List<(JsonRewriteNode Node, int SourceIndex)>(items.Count);
        filtered = 0;
        foreach ((JsonRewriteNode item, int sourceIndex) in items)
        {
            if (item.Kind == JsonRewriteNodeKind.ObjectValue)
            {
                if (IsType(item, "item_reference"))
                {
                    genericFacts.MarkArrayElementRemoved(
                        "input",
                        JsonPatchPredicate.ResponsesUnresolvableItem,
                        sourceIndex);
                    filtered++;
                    continue;
                }

                if (IsType(item, "function_call_output")
                    && GetString(item, "call_id") is { } outputCallId
                    && !callIds.Contains(outputCallId))
                {
                    genericFacts.MarkArrayElementRemoved(
                        "input",
                        JsonPatchPredicate.ResponsesUnresolvableItem,
                        sourceIndex);
                    filtered++;
                    continue;
                }
            }

            kept.Add((item, sourceIndex));
        }

        return kept;
    }

    private static bool ItemContainsRemoteImage(
        JsonRewriteNode item,
        int sourceIndex,
        Dictionary<int, HashSet<int>>? removedContentParts)
    {
        if (removedContentParts is null
            || !removedContentParts.TryGetValue(sourceIndex, out HashSet<int>? removedParts)
            || item.Kind != JsonRewriteNodeKind.ObjectValue
            || item.FindProperty("content") is not { Kind: JsonRewriteNodeKind.Array } content)
        {
            return ContainsRemoteImage(item);
        }

        foreach (JsonRewriteProperty property in item.Properties!)
        {
            if (string.Equals(property.Name, "content", StringComparison.Ordinal))
            {
                for (int index = 0; index < content.Elements!.Count; index++)
                {
                    if (!removedParts.Contains(index) && ContainsRemoteImage(content.Elements[index]))
                    {
                        return true;
                    }
                }
            }
            else if (ContainsRemoteImage(property.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsRemoteImage(JsonRewriteNode node)
    {
        if (node.Kind == JsonRewriteNodeKind.Array)
        {
            return node.Elements!.Any(ContainsRemoteImage);
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        if (IsType(node, "input_image")
            && node.FindProperty("image_url") is { Kind: JsonRewriteNodeKind.StringValue } imageUrlNode
            && imageUrlNode.TryGetString(out string? imageUrl)
            && imageUrl is not null
            && IsHttpUrl(imageUrl))
        {
            return true;
        }

        return node.Properties!.Any(static property => ContainsRemoteImage(property.Value));
    }

    private static bool IsHttpUrl(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static bool ItemContainsVisionContent(
        JsonRewriteNode item,
        int sourceIndex,
        Dictionary<int, HashSet<int>>? removedContentParts)
    {
        if (removedContentParts is null
            || !removedContentParts.TryGetValue(sourceIndex, out HashSet<int>? removedParts)
            || item.Kind != JsonRewriteNodeKind.ObjectValue
            || IsType(item, "input_image")
            || item.FindProperty("content") is not { Kind: JsonRewriteNodeKind.Array } content)
        {
            return ContainsVisionContent(item);
        }

        for (int index = 0; index < content.Elements!.Count; index++)
        {
            if (!removedParts.Contains(index) && ContainsVisionContent(content.Elements[index]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsVisionContent(JsonRewriteNode node)
    {
        if (node.Kind == JsonRewriteNodeKind.Array)
        {
            return node.Elements!.Any(ContainsVisionContent);
        }

        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        if (IsType(node, "input_image"))
        {
            return true;
        }

        return node.FindProperty("content") is { Kind: JsonRewriteNodeKind.Array } content
            && content.Elements!.Any(ContainsVisionContent);
    }

    private static bool ComputeHasAgentInitiator(List<(JsonRewriteNode Node, int SourceIndex)> items)
    {
        if (items.Count == 0)
        {
            return false;
        }

        JsonRewriteNode last = items[^1].Node;
        if (last.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return true;
        }

        JsonRewriteNode? role = last.FindProperty("role");
        if (role is null || !IsTruthy(role))
        {
            return true;
        }

        return GetString(last, "role") is { } roleText
            && string.Equals(roleText, "assistant", StringComparison.OrdinalIgnoreCase);
    }

    private static bool AnyItemContainsVision(
        List<(JsonRewriteNode Node, int SourceIndex)> items,
        int startIndex,
        Dictionary<int, HashSet<int>>? removedContentParts)
    {
        for (int index = startIndex; index < items.Count; index++)
        {
            if (ItemContainsVisionContent(items[index].Node, items[index].SourceIndex, removedContentParts))
            {
                return true;
            }
        }

        return false;
    }

    private static int CountPhaseItems(List<(JsonRewriteNode Node, int SourceIndex)> items, int startIndex)
    {
        int count = 0;
        for (int index = startIndex; index < items.Count; index++)
        {
            JsonRewriteNode item = items[index].Node;
            if (item.Kind != JsonRewriteNodeKind.ObjectValue
                || item.FindProperty("phase") is null)
            {
                continue;
            }

            JsonRewriteNode? type = item.FindProperty("type");
            if (type is null || IsType(item, "message"))
            {
                count++;
            }
        }

        return count;
    }

    private static int FindLatestCompactionIndex(List<(JsonRewriteNode Node, int SourceIndex)> items)
    {
        for (int index = items.Count - 1; index >= 0; index--)
        {
            JsonRewriteNode item = items[index].Node;
            if (IsType(item, "compaction"))
            {
                return index;
            }
        }

        return 0;
    }

    private static int FindMcpConnectorIndex(JsonRewriteNode? tools)
    {
        if (tools is not { Kind: JsonRewriteNodeKind.Array })
        {
            return -1;
        }

        for (int index = 0; index < tools.Elements!.Count; index++)
        {
            JsonRewriteNode tool = tools.Elements[index];
            if (tool.Kind == JsonRewriteNodeKind.ObjectValue
                && IsType(tool, "mcp")
                && tool.FindProperty("connector_id") is not null)
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsTruthy(JsonRewriteNode? node) =>
        node switch
        {
            null => false,
            { Kind: JsonRewriteNodeKind.Null or JsonRewriteNodeKind.False } => false,
            { Kind: JsonRewriteNodeKind.True } => true,
            { Kind: JsonRewriteNodeKind.Number } => node.TryGetNumber(out double number) && number != 0,
            { Kind: JsonRewriteNodeKind.StringValue } => !node.IsEmptyString(),
            { Kind: JsonRewriteNodeKind.Array } => true,
            { Kind: JsonRewriteNodeKind.ObjectValue } => true,
            _ => false,
        };

    /// <summary>
    /// Whether the marker strip leaves the string empty, and whether it changes it. Only a string that
    /// may hold the marker is materialized; without one the strip returns the text unchanged.
    /// </summary>
    private static bool StripsToEmpty(JsonRewriteNode node, ref SubagentMarkerPayload? marker, out bool changed)
    {
        changed = false;
        if (!JsonStringProbe.MayContainMarker(node.StringContent))
        {
            return node.IsEmptyString();
        }

        if (SubagentMarkerUtf8.TryInspect(node.RawSpan().Span, out changed, out bool emptied, out SubagentMarkerPayload? found))
        {
            marker ??= found;
            return emptied;
        }

        // A lone surrogate has no UTF-8 form.
        if (!node.TryGetString(out string? text) || text is null)
        {
            return node.IsEmptyString();
        }

        string stripped = SubagentMarkerText.Strip(text, out found);
        marker ??= found;
        changed = !string.Equals(stripped, text, StringComparison.Ordinal);
        return stripped.Length == 0;
    }

    private static bool HasString(JsonRewriteNode? node, string property, string expected) =>
        node is { Kind: JsonRewriteNodeKind.ObjectValue }
        && node.FindProperty(property) is { } value
        && value.StringEquals(expected);

    private static bool IsType(JsonRewriteNode node, string type) => HasString(node, "type", type);

    private static string? GetString(JsonRewriteNode? node, string property) =>
        node is { Kind: JsonRewriteNodeKind.ObjectValue }
        && node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;
}
