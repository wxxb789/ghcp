using System.Collections.ObjectModel;
using System.Text.Json;
using Ghcp.Kernel.JsonText;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// One registry entry for every `configFileSchema` key plus ghcp's own keys. A key that is present but has
/// no consumer in this build is still validated and kept; the startup warning names it and its goal.
/// </summary>
public static class GhcpConfigKeyRegistry
{
    private static readonly string[] ReasoningEfforts =
    [
        "none",
        "minimal",
        "low",
        "medium",
        "high",
        "xhigh",
        "max",
    ];

    public static IReadOnlyList<GhcpConfigKey> Keys { get; } = CreateKeys();

    public static IReadOnlySet<string> Names { get; } =
        Keys.Select(key => key.Name).ToHashSet(StringComparer.Ordinal);

    public static GhcpConfigKey? Find(string name) =>
        Keys.FirstOrDefault(key => string.Equals(key.Name, name, StringComparison.Ordinal));

    public static IReadOnlyList<string> DescribePendingKeys(GhcpConfigFile file)
    {
        var pending = new List<string>();
        foreach (GhcpConfigKey key in Keys)
        {
            if (!key.AppliedInThisBuild
                && Enumerable.Contains(file.PresentKeys, key.Name, StringComparer.Ordinal))
            {
                pending.Add($"{key.Name} ({key.OwnerGoal})");
            }
        }

        return pending;
    }

    public static GhcpConfigFile Build(IReadOnlyDictionary<string, object> values, ILogger? logger = null)
    {
        object? Get(string name) => values.TryGetValue(name, out object? value) ? value : null;

        return new GhcpConfigFile
        {
            PresentKeys = [.. Keys.Where(key => values.ContainsKey(key.Name)).Select(key => key.Name)],
            ModelFallback = (ModelFallbackConfig?)Get("modelFallback"),
            SmallModel = (string?)Get("smallModel"),
            CompactUseSmallModel = (bool?)Get("compactUseSmallModel"),
            UseFunctionApplyPatch = (bool?)Get("useFunctionApplyPatch"),
            ResponsesApiAutoCompactInput = (bool?)Get("responsesApiAutoCompactInput"),
            ResponsesApiAutoContextManagement = (bool?)Get("responsesApiAutoContextManagement"),
            ResponsesApiContextManagementModels = (IReadOnlyList<string>?)Get("responsesApiContextManagementModels"),
            ResponsesApiParameterFilters = (IReadOnlyList<ResponsesApiParameterFilter>?)Get("responsesApiParameterFilters"),
            ResponsesApiParameterFiltersReplaceDefault = (bool?)Get("responsesApiParameterFiltersReplaceDefault"),
            ChatCompletionsUseMaxCompletionTokens = (IReadOnlyList<string>?)Get("chatCompletionsUseMaxCompletionTokens"),
            ResponsesOfficialEmulator = (bool?)Get("responsesOfficialEmulator"),
            ResponsesChatCompletionsFallback = (bool?)Get("responsesChatCompletionsFallback"),
            CrossWireReach = (bool?)Get("crossWireReach"),
            AcceptToolReference = (bool?)Get("acceptToolReference"),
            ResponsesOfficialEmulatorTtlSeconds = (int?)Get("responsesOfficialEmulatorTtlSeconds"),
            ModelReasoningEfforts = (IReadOnlyDictionary<string, string>?)Get("modelReasoningEfforts"),
            ModelRewrites = (IReadOnlyList<ModelRewrite>?)Get("modelRewrites"),
            UpstreamQueueConcurrency = (long?)Get("upstreamQueueConcurrency"),
            UpstreamQueueMaxRetries = (int?)Get("upstreamQueueMaxRetries"),
            UpstreamRecoveryBudgetSeconds = (int?)Get("upstreamRecoveryBudgetSeconds"),
            OverloadFallbacks = Get("overloadFallbacks") is IReadOnlyDictionary<string, string> entries
                ? OverloadFallbackConfig.Sanitize(entries, logger)
                : null,
            UpstreamQueueBaseDelaySeconds = (long?)Get("upstreamQueueBaseDelaySeconds"),
            UpstreamQueueMaxDelaySeconds = (long?)Get("upstreamQueueMaxDelaySeconds"),
            GheDomain = (string?)Get("gheDomain"),
            M365 = (M365Config?)Get("m365"),
            AccountRouting = (AccountRoutingConfig?)Get("accountRouting"),
            GitHubApiBaseUrl = (string?)Get("githubApiBaseUrl"),
            GitHubBaseUrl = (string?)Get("githubBaseUrl"),
            ExtraCaCertsPath = (string?)Get("extraCaCertsPath"),
            EditorVersionUrl = (string?)Get("editorVersionUrl"),
            EditorVersionLocalProbe = (bool?)Get("editorVersionLocalProbe"),
        };
    }

    private static List<GhcpConfigKey> CreateKeys() =>
    [
        // ghc-proxy configFileSchema, in schema order.
        new("modelFallback", "0011a", true, ParseModelFallback),
        new("smallModel", "0011a", true, value => ConfigJson.Text(value, "smallModel")),
        new("compactUseSmallModel", "0011a", true, value => ConfigJson.Bool(value, "compactUseSmallModel")),
        new("useFunctionApplyPatch", "0008", true, value => ConfigJson.Bool(value, "useFunctionApplyPatch")),
        new("responsesApiAutoCompactInput", "0011b", false, value => ConfigJson.Bool(value, "responsesApiAutoCompactInput")),
        new("responsesApiAutoContextManagement", "0011b", false, value => ConfigJson.Bool(value, "responsesApiAutoContextManagement")),
        new("responsesApiContextManagementModels", "0011b", false, value => ConfigJson.TextArray(value, what: "responsesApiContextManagementModels")),
        new("responsesApiParameterFilters", "0011b", false, ParseParameterFilters),
        new("responsesApiParameterFiltersReplaceDefault", "0011b", false, value => ConfigJson.Bool(value, "responsesApiParameterFiltersReplaceDefault")),
        new("chatCompletionsUseMaxCompletionTokens", "0005", true, ParseIgnoredTokenArray),
        new("responsesOfficialEmulator", "0015", false, value => ConfigJson.Bool(value, "responsesOfficialEmulator")),
        new("responsesChatCompletionsFallback", "0010a", true, value => ConfigJson.Bool(value, "responsesChatCompletionsFallback")),
        new("acceptToolReference", "0011b", false, value => ConfigJson.Bool(value, "acceptToolReference")),
        new("responsesOfficialEmulatorTtlSeconds", "0015", false, value => ConfigJson.Number(value, 1, int.MaxValue, "responsesOfficialEmulatorTtlSeconds")),
        new("modelReasoningEfforts", "0011b", false, ParseReasoningEfforts),
        new("modelRewrites", "0011a", true, ParseModelRewrites),
        new("upstreamQueueConcurrency", "0012", true, value => ConfigJson.SafeInteger(value, 1, "upstreamQueueConcurrency")),
        new("upstreamQueueMaxRetries", "0012", true, value => ConfigJson.Number(value, 0, 2, "upstreamQueueMaxRetries")),
        new("upstreamRecoveryBudgetSeconds", "0012", true, value => ConfigJson.Number(value, 1, 120, "upstreamRecoveryBudgetSeconds")),
        new("overloadFallbacks", "0012", true, value => ConfigJson.TextRecord(value, "overloadFallbacks")),
        new("upstreamQueueBaseDelaySeconds", "0012", true, value => ConfigJson.SafeInteger(value, 0, "upstreamQueueBaseDelaySeconds")),
        new("upstreamQueueMaxDelaySeconds", "0012", true, value => ConfigJson.SafeInteger(value, 1, "upstreamQueueMaxDelaySeconds")),
        new("gheDomain", "0013", true, value => ConfigJson.Text(value, "gheDomain")),
        new("m365", "0019b", true, ParseM365),
        new("accountRouting", "0013", true, ParseAccountRouting),

        // ghcp-only keys (parity-matrix.md, security.md).
        new("githubApiBaseUrl", "0004", true, value => ConfigJson.Text(value, "githubApiBaseUrl")),
        new("githubBaseUrl", "0004", true, value => ConfigJson.Text(value, "githubBaseUrl")),
        new("editorVersionUrl", "0004b", true, value => ConfigJson.Text(value, "editorVersionUrl")),
        new("editorVersionLocalProbe", "0004b", true, value => ConfigJson.Bool(value, "editorVersionLocalProbe")),
        new("extraCaCertsPath", "0004c", true, ParseExtraCaCertsPath),
        new("crossWireReach", "0010b", true, value => ConfigJson.Bool(value, "crossWireReach")),
    ];

    private static string ParseExtraCaCertsPath(JsonElement value)
    {
        string path = ConfigJson.Text(value, "extraCaCertsPath");
        return path.Length > 0 ? path : throw new ConfigFieldException("expected a non-empty path");
    }

    private static ModelFallbackConfig ParseModelFallback(JsonElement value)
    {
        ConfigJson.EnsureObject(value, "modelFallback");
        ConfigJson.EnsureReadableNames(value, "modelFallback");
        return new ModelFallbackConfig(
            OptionalText(value, "claudeOpus"),
            OptionalText(value, "claudeSonnet"),
            OptionalText(value, "claudeHaiku"));
    }

    // The GPT-5 token-field shim was removed (decision 16); the key is accepted with any JSON shape,
    // ignored, and warned once by the resolver.
    private static List<string> ParseIgnoredTokenArray(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<string>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return [];
            }

            items.Add(item.GetString()!);
        }

        return items;
    }

    private static List<ResponsesApiParameterFilter> ParseParameterFilters(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new ConfigFieldException("expected an array for responsesApiParameterFilters");
        }

        var filters = new List<ResponsesApiParameterFilter>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            ConfigJson.EnsureObject(item, "responsesApiParameterFilters[]");
            ConfigJson.EnsureReadableNames(item, "responsesApiParameterFilters[]");
            JsonElement models = ConfigJson.RequiredProperty(item, "models", "responsesApiParameterFilters[]");
            JsonElement parameters = ConfigJson.RequiredProperty(item, "params", "responsesApiParameterFilters[]");

            filters.Add(new ResponsesApiParameterFilter(
                ConfigJson.TextArray(models, 1, "responsesApiParameterFilters[].models"),
                ConfigJson.TextArray(parameters, 1, "responsesApiParameterFilters[].params")));
        }

        return filters;
    }

    private static List<ModelRewrite> ParseModelRewrites(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new ConfigFieldException("expected an array for modelRewrites");
        }

        var rewrites = new List<ModelRewrite>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            ConfigJson.EnsureObject(item, "modelRewrites[]");
            ConfigJson.EnsureReadableNames(item, "modelRewrites[]");
            rewrites.Add(new ModelRewrite(
                ConfigJson.Text(ConfigJson.RequiredProperty(item, "from", "modelRewrites[]"), "modelRewrites[].from"),
                ConfigJson.Text(ConfigJson.RequiredProperty(item, "to", "modelRewrites[]"), "modelRewrites[].to")));
        }

        return rewrites;
    }

    private static Dictionary<string, string> ParseReasoningEfforts(JsonElement value)
    {
        ConfigJson.EnsureObject(value, "modelReasoningEfforts");
        var efforts = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (!JsonText.TryReadName(property, out string name))
            {
                throw new ConfigFieldException("a modelReasoningEfforts key is not valid UTF-16");
            }

            string effort = ConfigJson.Text(property.Value, "modelReasoningEfforts." + name);
            if (!ReasoningEfforts.Contains(effort, StringComparer.Ordinal))
            {
                throw new ConfigFieldException(
                    $"expected one of {string.Join(", ", ReasoningEfforts)} for modelReasoningEfforts.{name}");
            }

            efforts[name] = effort;
        }

        return efforts;
    }

    private static M365Config ParseM365(JsonElement value)
    {
        ConfigJson.EnsureObject(value, "m365");
        ConfigJson.EnsureReadableNames(value, "m365");

        string? account = OptionalText(value, "account");
        string? upn = OptionalText(value, "upn");
        IReadOnlyList<string> authBackends = ParseM365AuthBackends(value);
        JsonElement endpointElement = ConfigJson.OptionalProperty(value, "endpoint");
        Uri? endpoint = endpointElement.ValueKind == JsonValueKind.Undefined
            ? null
            : M365EndpointSchema.Parse(endpointElement);

        List<Uri>? endpoints = null;
        JsonElement endpointsElement = ConfigJson.OptionalProperty(value, "endpoints");
        if (endpointsElement.ValueKind != JsonValueKind.Undefined)
        {
            if (endpointsElement.ValueKind != JsonValueKind.Array)
            {
                throw new ConfigFieldException("expected an array for m365.endpoints");
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            endpoints = [];
            foreach (JsonElement item in endpointsElement.EnumerateArray())
            {
                Uri parsed = M365EndpointSchema.Parse(item);
                if (seen.Add(parsed.AbsoluteUri))
                {
                    endpoints.Add(parsed);
                }
            }
        }

        var extensions = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            string name = property.Name;
            if (name is not ("account" or "upn" or "endpoint" or "endpoints" or "authBackends"))
            {
                extensions[name] = property.Value.Clone();
            }
        }

        return new M365Config(account, upn, endpoint, endpoints, extensions, authBackends);
    }

    private static ReadOnlyCollection<string> ParseM365AuthBackends(JsonElement value)
    {
        JsonElement element = ConfigJson.OptionalProperty(value, "authBackends");
        if (element.ValueKind == JsonValueKind.Undefined)
        {
            return Array.AsReadOnly(["winrt", "msal"]);
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new ConfigFieldException("expected an array for m365.authBackends");
        }

        var backends = new List<string>();
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new ConfigFieldException("m365.authBackends entries must be strings");
            }

            string name = item.GetString() ?? string.Empty;
            if (name is not ("winrt" or "msal"))
            {
                throw new ConfigFieldException(
                    "m365.authBackends accepts only winrt and msal, in lowercase and without whitespace.");
            }

            if (backends.Contains(name, StringComparer.Ordinal))
            {
                throw new ConfigFieldException($"m365.authBackends contains duplicate backend '{name}'.");
            }

            backends.Add(name);
        }

        if (backends.Count == 0)
        {
            throw new ConfigFieldException("m365.authBackends must not be empty");
        }

        return backends.AsReadOnly();
    }

    private static AccountRoutingConfig ParseAccountRouting(JsonElement value) => AccountRoutingSchema.Parse(value);

    private static string? OptionalText(JsonElement value, string name)
    {
        JsonElement property = ConfigJson.OptionalProperty(value, name);
        return property.ValueKind == JsonValueKind.Undefined ? null : ConfigJson.Text(property, name);
    }
}
