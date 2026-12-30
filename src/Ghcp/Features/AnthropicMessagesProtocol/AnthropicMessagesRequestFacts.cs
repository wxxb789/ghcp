using System.Text;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>
/// The compact facts the Messages validator, passthrough decision and patch plan need, extracted from
/// the validated document in one pass (including the post-marker-strip survivor counts).
/// </summary>
public sealed class AnthropicMessagesRequestFacts
{
    public const string CompactSystemPromptPrefix =
        "You are a helpful AI assistant tasked with summarizing conversations";

    private static readonly byte[] CompactSystemPromptPrefixUtf8 =
        Encoding.UTF8.GetBytes(CompactSystemPromptPrefix);

    private AnthropicMessagesRequestFacts(
        ReadOnlyMemory<byte> body,
        JsonRewriteNode root,
        string model,
        bool hadBom,
        RequestFacts genericFacts,
        SubagentMarkerPayload? marker,
        bool streamTrue,
        bool outputFormatPresent,
        bool outputFormatNull,
        bool outputConfigPresent,
        bool outputConfigFormatPresent,
        OutputConfigFormatState effectiveFormatState,
        bool formatStrictPresent,
        bool formatDescriptionPresent,
        bool formatNamePresent,
        bool effectiveOutputConfigPresent,
        bool effortPresent,
        bool effortNull,
        string? effort,
        bool thinkingEnabled,
        double thinkingBudgetTokens,
        bool temperaturePresent,
        double temperature,
        bool topPPresent,
        double topP,
        double maxTokens,
        bool citationsPresent,
        int thinkingRemovedCount,
        int cacheControlSanitizedCount,
        int searchResultFlattenedCount)
    {
        Body = body;
        Root = root;
        Model = model;
        HadBom = hadBom;
        GenericFacts = genericFacts;
        Marker = marker;
        StreamTrue = streamTrue;
        OutputFormatPresent = outputFormatPresent;
        OutputFormatNull = outputFormatNull;
        OutputConfigPresent = outputConfigPresent;
        OutputConfigFormatPresent = outputConfigFormatPresent;
        EffectiveFormatState = effectiveFormatState;
        FormatStrictPresent = formatStrictPresent;
        FormatDescriptionPresent = formatDescriptionPresent;
        FormatNamePresent = formatNamePresent;
        EffectiveOutputConfigPresent = effectiveOutputConfigPresent;
        EffortPresent = effortPresent;
        EffortNull = effortNull;
        Effort = effort;
        ThinkingEnabled = thinkingEnabled;
        ThinkingBudgetTokens = thinkingBudgetTokens;
        TemperaturePresent = temperaturePresent;
        Temperature = temperature;
        TopPPresent = topPPresent;
        TopP = topP;
        MaxTokens = maxTokens;
        CitationsPresent = citationsPresent;
        ThinkingRemovedCount = thinkingRemovedCount;
        CacheControlSanitizedCount = cacheControlSanitizedCount;
        SearchResultFlattenedCount = searchResultFlattenedCount;
    }

    public ReadOnlyMemory<byte> Body { get; }

    internal JsonRewriteNode Root { get; }

    public string Model { get; }

    public bool HadBom { get; }

    public RequestFacts GenericFacts { get; }

    public bool HasMarker => Marker is not null;

    public SubagentMarkerPayload? Marker { get; }

    public bool StreamTrue { get; }

    public bool OutputFormatPresent { get; }

    public bool OutputFormatNull { get; }

    public bool OutputConfigPresent { get; }

    public bool OutputConfigFormatPresent { get; }

    public OutputConfigFormatState EffectiveFormatState { get; }

    public bool EffectiveFormatPresent => EffectiveFormatState == OutputConfigFormatState.Present;

    public bool FormatStrictPresent { get; }

    public bool FormatDescriptionPresent { get; }

    public bool FormatNamePresent { get; }

    public bool EffectiveOutputConfigPresent { get; }

    public bool EffortPresent { get; }

    public bool EffortNull { get; }

    public string? Effort { get; }

    public bool ThinkingEnabled { get; }

    internal bool ThinkingAdaptive { get; private init; }

    internal bool HasTools { get; private init; }

    internal bool FallbackVision { get; private init; }

    public bool CompactSystemPromptStart { get; private init; }

    public bool ThinkingPresent { get; private init; }

    public double ThinkingBudgetTokens { get; }

    public bool TemperaturePresent { get; }

    public double Temperature { get; }

    public bool TopPPresent { get; }

    public double TopP { get; }

    public double MaxTokens { get; }

    public bool CitationsPresent { get; }

    public int ThinkingRemovedCount { get; }

    public int CacheControlSanitizedCount { get; }

    public int SearchResultFlattenedCount { get; }

    internal static RequestFacts ReadSelectionFacts(JsonRewriteNode root)
    {
        JsonRewriteNode? format = ReadEffectiveFormat(
            root.FindProperty(AnthropicMessagesRequestValidator.LegacyOutputFormatKey),
            root.FindProperty("output_config")?.FindProperty("format"));
        return new RequestFacts
        {
            OutputConfigFormat = format switch
            {
                null => OutputConfigFormatState.Absent,
                { Kind: JsonRewriteNodeKind.Null } => OutputConfigFormatState.Null,
                _ => OutputConfigFormatState.Present,
            },
            OutputConfigFormatStrict = format?.FindProperty("strict") is not null,
            OutputConfigFormatDescription = format?.FindProperty("description") is not null,
        };
    }

    private static JsonRewriteNode? ReadEffectiveFormat(JsonRewriteNode? legacy, JsonRewriteNode? current) =>
        current is { Kind: not JsonRewriteNodeKind.Null } ? current
        : legacy is { Kind: not JsonRewriteNodeKind.Null } ? legacy
        : current;

    internal static AnthropicMessagesRequestFacts Create(
        ReadOnlyMemory<byte> body,
        JsonRewriteNode root,
        bool hadBom)
    {
        RequestFacts genericFacts = ReadSelectionFacts(root);
        string model = GetString(root, "model") ?? string.Empty;
        bool streamTrue = root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.True };

        JsonRewriteNode? legacy = root.FindProperty(AnthropicMessagesRequestValidator.LegacyOutputFormatKey);
        bool legacyPresent = legacy is not null;
        bool legacyNull = legacy is { Kind: JsonRewriteNodeKind.Null };
        bool legacyNonNull = legacyPresent && !legacyNull;

        JsonRewriteNode? config = root.FindProperty("output_config");
        bool configPresent = config is { Kind: JsonRewriteNodeKind.ObjectValue };
        JsonRewriteNode? configFormat = configPresent ? config!.FindProperty("format") : null;
        bool configFormatPresent = configFormat is not null && configFormat.Kind != JsonRewriteNodeKind.Null;

        bool namePresent = ReadEffectiveFormat(legacy, configFormat)?.FindProperty("name") is not null;
        bool effectiveConfigPresent = legacyNonNull || configPresent;
        JsonRewriteNode? effortNode = configPresent ? config!.FindProperty("effort") : null;

        JsonRewriteNode? thinking = root.FindProperty("thinking");
        string? thinkingType = thinking is not null ? GetString(thinking, "type") : null;
        bool thinkingEnabled = thinkingType == "enabled";
        double thinkingBudget = 0;
        if (thinkingEnabled
            && thinking!.FindProperty("budget_tokens") is { Kind: JsonRewriteNodeKind.Number } budget
            && budget.TryGetNumber(out double budgetValue))
        {
            thinkingBudget = budgetValue;
        }

        bool temperaturePresent = root.FindProperty("temperature") is not null;
        double temperature = TryGetNumber(root.FindProperty("temperature"));
        bool topPPresent = root.FindProperty("top_p") is not null;
        double topP = TryGetNumber(root.FindProperty("top_p"));
        double maxTokens = TryGetNumber(root.FindProperty("max_tokens"));
        bool citationsPresent = root.FindProperty("citations") is not null;

        int cacheSanitized = 0;
        int thinkingRemoved = 0;
        int searchFlattened = 0;
        SubagentMarkerPayload? marker = null;

        JsonRewriteNode? messages = root.FindProperty("messages");
        JsonRewriteNode? tools = root.FindProperty("tools");
        ScanSystem(root.FindProperty("system"), ref marker, ref cacheSanitized);
        ScanMessages(
            messages,
            ref marker,
            ref cacheSanitized,
            ref thinkingRemoved,
            ref searchFlattened);
        ScanTools(tools, ref cacheSanitized);

        if (legacyNonNull)
        {
            genericFacts.SetValue(
                string.Empty,
                JsonRewriteMessagesProducers.OutputFormatFactName,
                Encoding.UTF8.GetString(legacy!.RawSpan().Span));
        }

        if (configPresent)
        {
            genericFacts.SetValue(
                string.Empty,
                JsonRewriteMessagesProducers.OutputConfigPresentFactName,
                "true");
        }

        return new AnthropicMessagesRequestFacts(
            body,
            root,
            model,
            hadBom,
            genericFacts,
            marker,
            streamTrue,
            legacyPresent,
            legacyNull,
            configPresent,
            configFormatPresent,
            genericFacts.OutputConfigFormat,
            genericFacts.OutputConfigFormatStrict,
            genericFacts.OutputConfigFormatDescription,
            namePresent,
            effectiveConfigPresent,
            effortNode is not null,
            effortNode is { Kind: JsonRewriteNodeKind.Null },
            effortNode is { Kind: JsonRewriteNodeKind.StringValue } && effortNode.TryGetString(out string? effortValue)
                ? effortValue
                : null,
            thinkingEnabled,
            thinkingBudget,
            temperaturePresent,
            temperature,
            topPPresent,
            topP,
            maxTokens,
            citationsPresent,
            thinkingRemoved,
            cacheSanitized,
            searchFlattened)
        {
            ThinkingAdaptive = thinkingType == "adaptive",
            HasTools = tools is { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 },
            FallbackVision = JsonVisionContent.Contains(messages),
            CompactSystemPromptStart = IsCompactSystemPromptStart(root.FindProperty("system")),
            ThinkingPresent = thinking is { Kind: not JsonRewriteNodeKind.Null },
        };
    }

    private static bool IsCompactSystemPromptStart(JsonRewriteNode? system)
    {
        if (system is null)
        {
            return false;
        }

        if (system.Kind == JsonRewriteNodeKind.StringValue)
        {
            return StartsWithCompactPrefix(system);
        }

        if (system.Kind != JsonRewriteNodeKind.Array)
        {
            return false;
        }

        foreach (JsonRewriteNode block in system.Elements!)
        {
            if (block.Kind == JsonRewriteNodeKind.ObjectValue
                && block.FindProperty("text") is { } text
                && StartsWithCompactPrefix(text))
            {
                return true;
            }
        }

        return false;
    }

    private static bool StartsWithCompactPrefix(JsonRewriteNode node)
    {
        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            return false;
        }

        if (TryGetUnescapedContent(node, out ReadOnlySpan<byte> content))
        {
            return content.StartsWith(CompactSystemPromptPrefixUtf8);
        }

        return node.TryGetString(out string? text)
            && text is not null
            && text.StartsWith(CompactSystemPromptPrefix, StringComparison.Ordinal);
    }

    private static void ScanSystem(
        JsonRewriteNode? system,
        ref SubagentMarkerPayload? marker,
        ref int cacheSanitized)
    {
        if (system is null)
        {
            return;
        }

        if (system.Kind == JsonRewriteNodeKind.StringValue)
        {
            _ = ApplyMarker(system, ref marker);
            return;
        }

        if (system.Kind != JsonRewriteNodeKind.Array)
        {
            return;
        }

        var surviving = new List<JsonRewriteNode>();
        foreach (JsonRewriteNode block in system.Elements!)
        {
            if (block.Kind == JsonRewriteNodeKind.ObjectValue
                && GetString(block, "type") == "text"
                && block.FindProperty("text") is { Kind: JsonRewriteNodeKind.StringValue } textNode)
            {
                if (!ApplyMarker(textNode, ref marker))
                {
                    continue;
                }
            }

            surviving.Add(block);
        }

        if (surviving.Count == 0)
        {
            return;
        }

        foreach (JsonRewriteNode block in surviving)
        {
            if (HasCacheControlExtraKeys(block))
            {
                cacheSanitized++;
            }
        }
    }

    private static void ScanMessages(
        JsonRewriteNode? messages,
        ref SubagentMarkerPayload? marker,
        ref int cacheSanitized,
        ref int thinkingRemoved,
        ref int searchFlattened)
    {
        if (messages is not { Kind: JsonRewriteNodeKind.Array })
        {
            return;
        }

        foreach (JsonRewriteNode message in messages.Elements!)
        {
            if (message.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            string? role = GetString(message, "role");
            JsonRewriteNode? content = message.FindProperty("content");
            bool survives;
            List<JsonRewriteNode>? survivingBlocks = null;

            if (content is { Kind: JsonRewriteNodeKind.StringValue })
            {
                survives = ApplyMarker(content, ref marker);
            }
            else if (content is { Kind: JsonRewriteNodeKind.Array })
            {
                survivingBlocks = [];
                foreach (JsonRewriteNode block in content.Elements!)
                {
                    if (block.Kind == JsonRewriteNodeKind.ObjectValue
                        && GetString(block, "type") == "text"
                        && block.FindProperty("text") is { Kind: JsonRewriteNodeKind.StringValue } textNode)
                    {
                        if (!ApplyMarker(textNode, ref marker))
                        {
                            continue;
                        }
                    }

                    survivingBlocks.Add(block);
                }

                survives = survivingBlocks.Count > 0;
                if (survives
                    && string.Equals(role, "assistant", StringComparison.Ordinal))
                {
                    var filtered = new List<JsonRewriteNode>(survivingBlocks.Count);
                    foreach (JsonRewriteNode block in survivingBlocks)
                    {
                        if (IsPlaceholderThinking(block))
                        {
                            thinkingRemoved++;
                            continue;
                        }

                        filtered.Add(block);
                    }

                    survivingBlocks = filtered;
                }
            }
            else
            {
                survives = true;
            }

            if (!survives)
            {
                continue;
            }

            if (HasCacheControlExtraKeys(message))
            {
                cacheSanitized++;
            }

            if (survivingBlocks is null)
            {
                continue;
            }

            foreach (JsonRewriteNode block in survivingBlocks)
            {
                if (HasCacheControlExtraKeys(block))
                {
                    cacheSanitized++;
                }

                if ((string.Equals(role, "user", StringComparison.Ordinal)
                        || string.Equals(role, "assistant", StringComparison.Ordinal))
                    && block.Kind == JsonRewriteNodeKind.ObjectValue
                    && GetString(block, "type") is "tool_result" or "mcp_tool_result"
                    && block.FindProperty("content") is { Kind: JsonRewriteNodeKind.Array } resultContent
                    && IsMixedSearchResultContent(resultContent.Elements!))
                {
                    searchFlattened++;
                }
            }
        }
    }

    private static void ScanTools(JsonRewriteNode? tools, ref int cacheSanitized)
    {
        if (tools is not { Kind: JsonRewriteNodeKind.Array })
        {
            return;
        }

        foreach (JsonRewriteNode tool in tools.Elements!)
        {
            if (HasCacheControlExtraKeys(tool))
            {
                cacheSanitized++;
            }
        }
    }

    private static bool ApplyMarker(JsonRewriteNode stringNode, ref SubagentMarkerPayload? marker)
    {
        // Without escapes the decoded text is a one-to-one mapping of the raw bytes, so a marker that
        // is not in the raw content cannot be in the text: skip materializing the string, which is the
        // bulk of the request body.
        if (TryGetUnescapedContent(stringNode, out ReadOnlySpan<byte> content)
            && content.IndexOf(SubagentMarkerText.PrefixUtf8) < 0)
        {
            return !content.IsEmpty;
        }

        if (!stringNode.TryGetString(out string? text) || text is null)
        {
            return false;
        }

        string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? found);
        marker ??= found;
        return stripped.Length > 0;
    }

    /// <summary>
    /// The raw content bytes between a string token's quotes. False when the token has an escape (its
    /// decoded text is not a byte-for-byte mapping) or was not parsed from source bytes.
    /// </summary>
    private static bool TryGetUnescapedContent(JsonRewriteNode node, out ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> raw = node.RawSpan().Span;
        if (raw.Length < 2 || raw[0] != (byte)'"' || raw[^1] != (byte)'"')
        {
            content = default;
            return false;
        }

        content = raw[1..^1];
        return content.IndexOf((byte)'\\') < 0;
    }

    private static bool HasCacheControlExtraKeys(JsonRewriteNode node)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue
            || node.FindProperty("cache_control") is not { } cacheControl)
        {
            return false;
        }

        return JsonRewriteMessagesPredicates.HasCacheControlExtraKeys(cacheControl);
    }

    private static bool IsPlaceholderThinking(JsonRewriteNode block)
    {
        if (block.Kind != JsonRewriteNodeKind.ObjectValue
            || GetString(block, "type") != "thinking")
        {
            return false;
        }

        bool validThinking = GetString(block, "thinking") is { Length: > 0 } thinking
            && thinking != "Thinking...";
        string? signature = GetString(block, "signature");
        bool validSignature = signature is { Length: > 0 }
            && !signature.Contains('@', StringComparison.Ordinal)
            && !signature.StartsWith("cm1#", StringComparison.Ordinal);
        return !(validThinking && validSignature);
    }

    private static bool IsMixedSearchResultContent(List<JsonRewriteNode> content)
    {
        bool hasSearch = false;
        bool hasOther = false;
        foreach (JsonRewriteNode block in content)
        {
            if (block.Kind == JsonRewriteNodeKind.ObjectValue && GetString(block, "type") == "search_result")
            {
                hasSearch = true;
            }
            else
            {
                hasOther = true;
            }
        }

        return hasSearch && hasOther;
    }

    private static string? GetString(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;

    private static double TryGetNumber(JsonRewriteNode? node) =>
        node is { Kind: JsonRewriteNodeKind.Number } && node.TryGetNumber(out double value) ? value : 0;
}
