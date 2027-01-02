using System.Text;
using Ghcp.Kernel.JsonProbe;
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

    private static RequestFacts ReadSelectionFacts(JsonProbeValue root)
    {
        JsonProbeValue format = ReadEffectiveFormat(
            root.Property("output_format"u8),
            root.Property("output_config"u8).Property("format"u8));
        return new RequestFacts
        {
            OutputConfigFormat = !format.Exists ? OutputConfigFormatState.Absent
                : format.IsNull ? OutputConfigFormatState.Null
                : OutputConfigFormatState.Present,
            OutputConfigFormatStrict = format.Property("strict"u8).Exists,
            OutputConfigFormatDescription = format.Property("description"u8).Exists,
        };
    }

    private static JsonProbeValue ReadEffectiveFormat(JsonProbeValue legacy, JsonProbeValue current) =>
        current.Exists && !current.IsNull ? current
        : legacy.Exists && !legacy.IsNull ? legacy
        : current;

    internal static AnthropicMessagesRequestFacts Create(
        ReadOnlyMemory<byte> body,
        JsonProbeValue root,
        bool hadBom)
    {
        RequestFacts genericFacts = ReadSelectionFacts(root);
        string model = root.Property("model"u8).Decode() ?? string.Empty;
        bool streamTrue = root.Property("stream"u8).IsTrue;

        JsonProbeValue legacy = root.Property("output_format"u8);
        bool legacyPresent = legacy.Exists;
        bool legacyNull = legacy.IsNull;
        bool legacyNonNull = legacyPresent && !legacyNull;

        JsonProbeValue config = root.Property("output_config"u8);
        bool configPresent = config.IsObject;
        JsonProbeValue configFormat = config.Property("format"u8);
        bool configFormatPresent = configFormat.Exists && !configFormat.IsNull;

        bool namePresent = ReadEffectiveFormat(legacy, configFormat).Property("name"u8).Exists;
        bool effectiveConfigPresent = legacyNonNull || configPresent;
        JsonProbeValue effort = config.Property("effort"u8);

        JsonProbeValue thinking = root.Property("thinking"u8);
        JsonProbeValue thinkingType = thinking.Property("type"u8);
        bool thinkingEnabled = thinkingType.TextEquals("enabled"u8);
        double thinkingBudget = thinkingEnabled ? ReadNumber(thinking.Property("budget_tokens"u8)) : 0;

        JsonProbeValue temperatureValue = root.Property("temperature"u8);
        JsonProbeValue topPValue = root.Property("top_p"u8);
        bool temperaturePresent = temperatureValue.Exists;
        double temperature = ReadNumber(temperatureValue);
        bool topPPresent = topPValue.Exists;
        double topP = ReadNumber(topPValue);
        double maxTokens = ReadNumber(root.Property("max_tokens"u8));
        bool citationsPresent = root.Property("citations"u8).Exists;

        int cacheSanitized = 0;
        int thinkingRemoved = 0;
        int searchFlattened = 0;
        SubagentMarkerPayload? marker = null;

        JsonProbeValue messages = root.Property("messages"u8);
        JsonProbeValue tools = root.Property("tools"u8);
        JsonProbeValue system = root.Property("system"u8);
        ScanSystem(system, ref marker, ref cacheSanitized);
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
                Encoding.UTF8.GetString(legacy.Raw));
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
            effort.Exists,
            effort.IsNull,
            AnthropicMessagesRequestValidator.ReadEffort(effort),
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
            ThinkingAdaptive = thinkingType.TextEquals("adaptive"u8),
            HasTools = tools.IsArray && tools.Count > 0,
            FallbackVision = JsonVisionContent.Contains(messages),
            CompactSystemPromptStart = IsCompactSystemPromptStart(system),
            ThinkingPresent = thinking.Exists && !thinking.IsNull,
        };
    }

    private static bool IsCompactSystemPromptStart(JsonProbeValue system)
    {
        if (system.IsString)
        {
            return StartsWithCompactPrefix(system);
        }

        foreach (JsonProbeValue block in system.Elements())
        {
            if (StartsWithCompactPrefix(block.Property("text"u8)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool StartsWithCompactPrefix(JsonProbeValue text) =>
        text.IsString && JsonStringProbe.StartsWith(text.Content, CompactSystemPromptPrefixUtf8);

    private static void ScanSystem(
        JsonProbeValue system,
        ref SubagentMarkerPayload? marker,
        ref int cacheSanitized)
    {
        if (system.IsString)
        {
            _ = ApplyMarker(system, ref marker);
            return;
        }

        foreach (JsonProbeValue block in system.Elements())
        {
            if (SurvivesMarkerStrip(block, ref marker) && HasCacheControlExtraKeys(block))
            {
                cacheSanitized++;
            }
        }
    }

    private static bool SurvivesMarkerStrip(JsonProbeValue block, ref SubagentMarkerPayload? marker)
    {
        JsonProbeValue text = block.Property("text"u8);
        return !(text.IsString && block.Property("type"u8).TextEquals("text"u8)) || ApplyMarker(text, ref marker);
    }

    private static void ScanMessages(
        JsonProbeValue messages,
        ref SubagentMarkerPayload? marker,
        ref int cacheSanitized,
        ref int thinkingRemoved,
        ref int searchFlattened)
    {
        foreach (JsonProbeValue message in messages.Elements())
        {
            if (!message.IsObject)
            {
                continue;
            }

            JsonProbeValue role = message.Property("role"u8);
            bool assistant = role.TextEquals("assistant"u8);
            bool toolResults = assistant || role.TextEquals("user"u8);
            JsonProbeValue content = message.Property("content"u8);
            bool survives = true;

            if (content.IsString)
            {
                survives = ApplyMarker(content, ref marker);
            }
            else if (content.IsArray)
            {
                survives = false;
                foreach (JsonProbeValue block in content.Elements())
                {
                    if (!SurvivesMarkerStrip(block, ref marker))
                    {
                        continue;
                    }

                    survives = true;
                    if (assistant && IsPlaceholderThinking(block))
                    {
                        thinkingRemoved++;
                        continue;
                    }

                    if (HasCacheControlExtraKeys(block))
                    {
                        cacheSanitized++;
                    }

                    if (toolResults && IsMixedSearchToolResult(block))
                    {
                        searchFlattened++;
                    }
                }
            }

            if (survives && HasCacheControlExtraKeys(message))
            {
                cacheSanitized++;
            }
        }
    }

    private static void ScanTools(JsonProbeValue tools, ref int cacheSanitized)
    {
        foreach (JsonProbeValue tool in tools.Elements())
        {
            if (HasCacheControlExtraKeys(tool))
            {
                cacheSanitized++;
            }
        }
    }

    private static bool ApplyMarker(JsonProbeValue text, ref SubagentMarkerPayload? marker)
    {
        // Only a string that may hold the marker is materialized: the text is the bulk of the request
        // body, and without a marker the strip leaves it unchanged.
        ReadOnlySpan<byte> content = text.Content;
        if (!JsonStringProbe.MayContainMarker(content))
        {
            return !content.IsEmpty;
        }

        string stripped = SubagentMarkerText.Strip(text.Decode()!, out SubagentMarkerPayload? found);
        marker ??= found;
        return stripped.Length > 0;
    }

    private static bool HasCacheControlExtraKeys(JsonProbeValue node)
    {
        JsonProbeValue cacheControl = node.Property("cache_control"u8);
        if (cacheControl.IsArray)
        {
            return cacheControl.Count > 0;
        }

        foreach (JsonProbeProperty property in cacheControl.Properties())
        {
            if (!property.NameIs("type"u8))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Keeps a thinking block only with a non-empty, non-placeholder `thinking` and a non-empty `signature`
    /// without '@' that does not start with "cm1#". Decided on the raw bytes: neither string is decoded.
    /// </summary>
    private static bool IsPlaceholderThinking(JsonProbeValue block)
    {
        if (!block.Property("type"u8).TextEquals("thinking"u8))
        {
            return false;
        }

        JsonProbeValue thinking = block.Property("thinking"u8);
        JsonProbeValue signature = block.Property("signature"u8);
        bool validThinking = thinking.IsNonEmptyString && !thinking.TextEquals("Thinking..."u8);
        bool validSignature = signature.IsNonEmptyString
            && !JsonStringProbe.Contains(signature.Content, (byte)'@')
            && !JsonStringProbe.StartsWith(signature.Content, "cm1#"u8);
        return !(validThinking && validSignature);
    }

    private static bool IsMixedSearchToolResult(JsonProbeValue block)
    {
        JsonProbeValue type = block.Property("type"u8);
        if (!type.TextEquals("tool_result"u8) && !type.TextEquals("mcp_tool_result"u8))
        {
            return false;
        }

        bool hasSearch = false;
        bool hasOther = false;
        foreach (JsonProbeValue item in block.Property("content"u8).Elements())
        {
            if (item.Property("type"u8).TextEquals("search_result"u8))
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

    private static double ReadNumber(JsonProbeValue value) => value.TryGetNumber(out double number) ? number : 0;
}
