using System.Text.Json;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Catalog = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.DashboardModels;

/// <summary>Reference Dashboard model projection including billing normalization and sparse metadata.</summary>
public static class DashboardModelProjection
{
    private const string MessagesEndpoint = "/v1/messages";
    private const string ResponsesEndpoint = "/responses";
    private const string ChatEndpoint = "/chat/completions";

    public static DashboardModel Project(CopilotModel model, bool responsesChatCompletionsFallback)
    {
        ArgumentNullException.ThrowIfNull(model);
        string id = model.Id.ValueKind == JsonValueKind.String ? model.Id.GetString() ?? string.Empty : string.Empty;
        bool nativeMessagesAvailable = Catalog.SupportsEndpoint(model, MessagesEndpoint);
        bool responsesAvailable = Catalog.SupportsEndpoint(model, ResponsesEndpoint);
        bool chatAvailable = Catalog.SupportsEndpoint(model, ChatEndpoint);
        bool imageOnly = IsImageOnly(model, nativeMessagesAvailable, responsesAvailable, chatAvailable);
        bool outputConfig = CopilotModelQuirks.SupportsOutputConfig(model);
        bool nativeStructuredOutput = CopilotModelQuirks.SupportsStructuredOutputs(model);
        string? defaultResponsesStrategy = responsesAvailable
            ? "responses-passthrough"
            : responsesChatCompletionsFallback && chatAvailable
                ? "responses-chat-completions"
                : null;
        string defaultMessagesStrategy = imageOnly
            ? "unavailable"
            : nativeMessagesAvailable
                ? "native-messages"
                : responsesAvailable
                    ? "responses-api"
                    : "chat-completions";
        IReadOnlyList<string> endpoints = (model.SupportedEndpoints ?? [])
            .Where(static endpoint => endpoint is not null && endpoint.StartsWith('/') && endpoint.Length <= 128)
            .ToList();
        return new DashboardModel
        {
            Id = id,
            Name = RawOrNull(model.Name),
            Vendor = RawOrNull(model.Vendor),
            Version = RawOrNull(model.Version),
            Preview = RawOrNull(model.Preview),
            PickerEnabled = RawOrNull(model.PickerEnabled),
            Upstream = new DashboardModelUpstream
            {
                Endpoints = endpoints,
                Capabilities = ProjectCapabilities(model.Capabilities),
                Policy = model.Policy is null ? null : ProjectPolicy(model.Policy),
                Billing = ProjectBilling(model.Billing),
            },
            Effective = new DashboardModelEffective
            {
                DefaultMessagesStrategy = defaultMessagesStrategy,
                NativeMessagesAvailable = nativeMessagesAvailable,
                ResponsesAvailable = responsesAvailable,
                NativeResponsesAvailable = responsesAvailable,
                DefaultResponsesStrategy = defaultResponsesStrategy,
                OutputConfig = outputConfig,
                NativeStructuredOutput = nativeStructuredOutput,
                MessagesStructuredOutput = (nativeMessagesAvailable || responsesAvailable)
                    && outputConfig
                    && nativeStructuredOutput,
                ToolCalls = model.Capabilities?.Supports?.ToolCalls ?? false,
                Vision = model.Capabilities?.Supports?.Vision ?? false,
                AdaptiveThinking = CopilotModelQuirks.SupportsAdaptiveThinking(model),
                ReasoningEffort = model.Capabilities?.Supports?.ReasoningEffort is { } efforts
                    ? [.. efforts]
                    : [],
                ResponsesParameterFilters = [],
                ContextManagement = false,
                ChatTokenParameter = "max_completion_tokens",
            },
        };
    }

    private static bool IsImageOnly(
        CopilotModel model,
        bool messages,
        bool responses,
        bool chat)
    {
        bool images = Catalog.SupportsEndpoint(model, "/v1/images/generations")
            || Catalog.SupportsEndpoint(model, "/v1/images/edits");
        return images && !chat && !messages && !responses;
    }

    private static JsonElement? RawOrNull(JsonElement element) =>
        element.ValueKind == JsonValueKind.Undefined ? null : element;

    private static DashboardModelCapabilities ProjectCapabilities(CopilotModelCapabilities? capabilities)
    {
        CopilotModelLimits? limits = capabilities?.Limits;
        CopilotModelSupports? supports = capabilities?.Supports;
        DashboardVisionLimits? vision = limits?.Vision is null
            ? null
            : new DashboardVisionLimits
            {
                MaxPromptImageSize = RawOrNull(limits.Vision.MaxPromptImageSize),
                MaxPromptImages = RawOrNull(limits.Vision.MaxPromptImages),
                SupportedMediaTypes = limits.Vision.SupportedMediaTypes is { } mediaTypes ? [.. mediaTypes] : null,
            };
        return new DashboardModelCapabilities
        {
            Family = capabilities is null ? null : RawOrNull(capabilities.Family),
            CapabilityObject = capabilities is null ? null : RawOrNull(capabilities.CapabilityObject),
            Tokenizer = capabilities is null ? null : RawOrNull(capabilities.Tokenizer),
            CapabilityType = capabilities is null ? null : RawOrNull(capabilities.CapabilityType),
            Limits = new DashboardModelLimits
            {
                MaxContextWindowTokens = limits is null ? null : RawOrNull(limits.MaxContextWindowTokens),
                MaxOutputTokens = limits is null ? null : RawOrNull(limits.MaxOutputTokens),
                MaxPromptTokens = limits is null ? null : RawOrNull(limits.MaxPromptTokens),
                MaxInputs = limits is null ? null : RawOrNull(limits.MaxInputs),
                Vision = vision,
            },
            Supports = new DashboardModelSupports
            {
                ToolCalls = supports?.ToolCalls,
                ParallelToolCalls = supports?.ParallelToolCalls,
                Dimensions = supports?.Dimensions,
                AdaptiveThinking = supports?.AdaptiveThinking,
                Vision = supports?.Vision,
                Streaming = supports?.Streaming,
                StructuredOutputs = supports?.StructuredOutputs,
                ReasoningEffort = supports?.ReasoningEffort is { } efforts ? [.. efforts] : null,
            },
        };
    }

    private static DashboardModelPolicy ProjectPolicy(CopilotModelPolicy policy) => new()
    {
        State = RawOrNull(policy.State),
        Terms = RawOrNull(policy.Terms),
    };

    private static DashboardModelBilling? ProjectBilling(CopilotModelBilling? billing)
    {
        CopilotModelTokenPrices? source = billing?.TokenPrices;
        if (source is null || !TryReadNonNegative(source.BatchSize, out double batchSize))
        {
            return null;
        }

        DashboardTokenPriceTier? standard = ProjectTokenPriceTier(source.Default, batchSize);
        DashboardTokenPriceTier? longContext = ProjectTokenPriceTier(source.LongContext, batchSize);
        if (standard is null
            || (batchSize == 0 && source.LongContext is not null && longContext is null))
        {
            return null;
        }

        bool distinct = longContext is not null && HasDistinctField(source.Default, source.LongContext);
        return new DashboardModelBilling
        {
            TokenPrices = new DashboardTokenPrices
            {
                BatchSize = batchSize,
                Default = standard,
                LongContext = distinct ? longContext : null,
            },
        };
    }

    private static bool HasDistinctField(CopilotModelTokenPriceTier? standard, CopilotModelTokenPriceTier? longContext) =>
        !RawEquals(standard?.InputPrice, longContext?.InputPrice)
        || !RawEquals(standard?.OutputPrice, longContext?.OutputPrice)
        || !RawEquals(standard?.CacheReadPrice, longContext?.CacheReadPrice)
        || !RawEquals(standard?.CacheWritePrice, longContext?.CacheWritePrice)
        || !RawEquals(standard?.ImageInputPrice, longContext?.ImageInputPrice)
        || !RawEquals(standard?.ImageOutputPrice, longContext?.ImageOutputPrice);

    private static bool RawEquals(JsonElement? left, JsonElement? right)
    {
        JsonElement a = left ?? default;
        JsonElement b = right ?? default;
        if (a.ValueKind == JsonValueKind.Undefined || b.ValueKind == JsonValueKind.Undefined)
        {
            return a.ValueKind == b.ValueKind;
        }

        return a.GetRawText() == b.GetRawText();
    }

    private static DashboardTokenPriceTier? ProjectTokenPriceTier(CopilotModelTokenPriceTier? tier, double batchSize)
    {
        double? input = null;
        double? output = null;
        double? cacheRead = null;
        double? cacheWrite = null;
        double? imageInput = null;
        double? imageOutput = null;
        bool hasPrice = false;
        if (!TryProjectPrice(tier?.InputPrice, batchSize, out input))
        {
            return null;
        }

        hasPrice |= input is not null;
        if (!TryProjectPrice(tier?.OutputPrice, batchSize, out output))
        {
            return null;
        }

        hasPrice |= output is not null;
        if (!TryProjectPrice(tier?.CacheReadPrice, batchSize, out cacheRead))
        {
            return null;
        }

        hasPrice |= cacheRead is not null;
        if (!TryProjectPrice(tier?.CacheWritePrice, batchSize, out cacheWrite))
        {
            return null;
        }

        hasPrice |= cacheWrite is not null;
        if (!TryProjectPrice(tier?.ImageInputPrice, batchSize, out imageInput))
        {
            return null;
        }

        hasPrice |= imageInput is not null;
        if (!TryProjectPrice(tier?.ImageOutputPrice, batchSize, out imageOutput))
        {
            return null;
        }

        hasPrice |= imageOutput is not null;
        if (!hasPrice)
        {
            return null;
        }

        double? maxPromptTokens = tier is not null
            && TryReadNonNegative(tier.MaxPromptTokens, out double max)
            ? max
            : null;
        return new DashboardTokenPriceTier
        {
            Input = input,
            Output = output,
            CacheRead = cacheRead,
            CacheWrite = cacheWrite,
            ImageInput = imageInput,
            ImageOutput = imageOutput,
            MaxPromptTokens = maxPromptTokens,
        };
    }

    private static bool TryProjectPrice(JsonElement? element, double batchSize, out double? usd)
    {
        usd = null;
        if (element is null || element.Value.ValueKind == JsonValueKind.Undefined)
        {
            return true;
        }

        if (!TryReadNonNegative(element.Value, out double credits)
            || (batchSize == 0 && credits != 0))
        {
            return false;
        }

        double normalized = credits == 0 ? 0 : (credits / batchSize) * 10_000;
        if (!double.IsFinite(normalized))
        {
            return false;
        }

        double rounded = Math.Round(normalized, 6, MidpointRounding.AwayFromZero);
        usd = rounded == 0 && normalized != 0 ? normalized : rounded;
        return true;
    }

    private static bool TryReadNonNegative(JsonElement element, out double value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number
            || !element.TryGetDouble(out double parsed)
            || !double.IsFinite(parsed)
            || parsed < 0)
        {
            return false;
        }

        value = parsed;
        return true;
    }
}
