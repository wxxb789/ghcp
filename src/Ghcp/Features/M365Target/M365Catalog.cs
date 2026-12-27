using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
// Recovery configuration crosses the ModelCatalog seam so this slice owns no UpstreamRecovery edge.
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.M365Target;

/// <summary>
/// The M365 gateway catalog source: <c>GET &lt;selected endpoint&gt;/models</c> through the target's
/// dispatcher and bearer source, normalized to the served Messages/Responses surface.
/// </summary>
public sealed class M365Catalog : IModelCatalogSource
{
    public const string EmptyCatalogMessage = "M365 model catalog returned no /v1/messages or /responses models";

    private const string MessagesEndpoint = "/v1/messages";
    private const string ResponsesEndpoint = "/responses";
    private const long MaxOutputTokens = 128_000;

    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Normalizes a gateway payload into the served models.</summary>
    public static List<CopilotModel> Normalize(JsonElement payload)
    {
        M365CatalogPayload? parsed;
        try
        {
            parsed = payload.Deserialize(M365CatalogJsonContext.Default.M365CatalogPayload);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        return Normalize(parsed);
    }

    public static List<CopilotModel> NormalizeText(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return Normalize(document.RootElement);
    }

    public async Task<ModelCatalogLoadResult> LoadAsync(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        UpstreamTimeoutPolicy? timeout,
        CancellationToken cancellationToken,
        List<string>? effects = null,
        ModelCatalogRecovery? configureRecovery = null)
    {
        using UpstreamTimeoutPolicy catalogTimeout = dispatcher.CreateTimeout(CatalogTimeout, cancellationToken);
        var recovery = dispatcher.CreateRecovery(null, effects);
        configureRecovery?.Apply(recovery);
        UpstreamExchange exchange;
        try
        {
            exchange = await dispatcher.SendAsync(
                new UpstreamAttempt(
                    bearerSource,
                    HttpMethod.Get,
                    "models",
                    null,
                    null,
                    UpstreamRetryClass.EffectFree,
                    Recovery: recovery,
                    Timeout: catalogTimeout,
                    DefaultError: "Failed to get models"),
                cancellationToken);
        }
        catch (UpstreamFailureException ex) when (ex.StatusCode is 401 or 403)
        {
            throw new M365CatalogAccessDeniedException(ex.StatusCode);
        }

        await using (exchange)
        {
            M365CatalogPayload? payload;
            try
            {
                await using Stream stream = await exchange.Response.Content.ReadAsStreamAsync(exchange.Token);
                payload = await JsonSerializer.DeserializeAsync(
                    stream,
                    M365CatalogJsonContext.Default.M365CatalogPayload,
                    exchange.Token);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or ObjectDisposedException or SocketException
                && exchange.Token.IsCancellationRequested
                && !cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(ex.Message, ex, exchange.Token);
            }
            catch (JsonException ex)
            {
                exchange.Token.ThrowIfCancellationRequested();
                throw new ModelCatalogException($"the M365 model catalog is not valid JSON: {ex.Message}");
            }

            List<CopilotModel> models;
            try
            {
                models = Normalize(payload);
            }
            catch (ModelCatalogException) when (exchange.Token.IsCancellationRequested)
            {
                throw new OperationCanceledException(exchange.Token);
            }

            exchange.Token.ThrowIfCancellationRequested();
            return new ModelCatalogLoadResult(models);
        }
    }

    private static List<CopilotModel> Normalize(M365CatalogPayload? payload)
    {
        var models = new List<CopilotModel>();
        if (payload?.Data is { } entries)
        {
            foreach (M365CatalogEntry? entry in entries)
            {
                if (entry is not null && CreateModel(entry) is { } model)
                {
                    models.Add(model);
                }
            }
        }

        if (models.Count == 0)
        {
            throw new ModelCatalogException(EmptyCatalogMessage);
        }

        return models;
    }

    private static CopilotModel? CreateModel(M365CatalogEntry entry)
    {
        string id = entry.Id.ValueKind == JsonValueKind.String ? entry.Id.GetString() ?? string.Empty : string.Empty;
        List<string> endpoints = StringsOf(entry.SupportedEndpoints)
            .Where(endpoint => endpoint is MessagesEndpoint or ResponsesEndpoint)
            .ToList();
        if (id.Length == 0 || endpoints.Count == 0)
        {
            return null;
        }

        JsonElement limitsElement = entry.Capabilities.ValueKind == JsonValueKind.Object
            && entry.Capabilities.TryGetProperty("limits", out JsonElement limits)
            && limits.ValueKind == JsonValueKind.Object
            ? limits
            : default;
        JsonElement contextWindow = limitsElement.ValueKind == JsonValueKind.Object
            && limitsElement.TryGetProperty("max_context_window_tokens", out JsonElement context)
            && context.ValueKind == JsonValueKind.Number
            ? context
            : default;
        JsonElement supportsElement = entry.Capabilities.ValueKind == JsonValueKind.Object
            && entry.Capabilities.TryGetProperty("supports", out JsonElement supports)
            ? supports
            : default;
        List<string> reasoningEfforts = supportsElement.ValueKind == JsonValueKind.Object
            && supportsElement.TryGetProperty("reasoning_effort", out JsonElement reasoning)
            ? StringsOf(reasoning)
            : [];

        string name = entry.Name.ValueKind == JsonValueKind.String ? entry.Name.GetString() ?? id : id;
        string publisher = entry.Publisher.ValueKind == JsonValueKind.String
            ? (entry.Publisher.GetString() ?? string.Empty).ToLowerInvariant()
            : "anthropic";
        if (publisher.Length == 0)
        {
            publisher = "anthropic";
        }

        int dash = id.LastIndexOf('-');
        string version = dash >= 0 ? id[(dash + 1)..] : id;
        bool messages = endpoints.Contains(MessagesEndpoint, StringComparer.Ordinal);
        var limitsModel = new CopilotModelLimits();
        if (messages)
        {
            limitsModel.MaxOutputTokens = M365CatalogValue.Number(MaxOutputTokens);
        }

        if (contextWindow.ValueKind == JsonValueKind.Number)
        {
            limitsModel.MaxContextWindowTokens = contextWindow.Clone();
            limitsModel.MaxPromptTokens = contextWindow.Clone();
        }

        var supportsModel = new CopilotModelSupports
        {
            ToolCalls = true,
            ParallelToolCalls = true,
            Streaming = true,
        };
        if (reasoningEfforts.Count > 0)
        {
            supportsModel.ReasoningEffort = reasoningEfforts;
        }

        return new CopilotModel
        {
            Id = entry.Id.Clone(),
            Name = M365CatalogValue.String(name),
            Vendor = M365CatalogValue.String(publisher),
            Version = M365CatalogValue.String(version),
            Preview = M365CatalogValue.Bool(false),
            PickerEnabled = M365CatalogValue.Bool(true),
            SupportedEndpoints = endpoints,
            Capabilities = new CopilotModelCapabilities
            {
                Family = M365CatalogValue.String(id),
                CapabilityObject = M365CatalogValue.String("model_capabilities"),
                CapabilityType = M365CatalogValue.String("chat"),
                Tokenizer = M365CatalogValue.String("cl100k_base"),
                Limits = limitsModel,
                Supports = supportsModel,
            },
        };
    }

    private static List<string> StringsOf(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var strings = new List<string>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                strings.Add(item.GetString()!);
            }
        }

        return strings;
    }
}
