using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.JsonText;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.ModelCatalog;

/// <summary>
/// `GET {copilot base}/models` cached once, with ghc-proxy's lazy-load single flight
/// (factory.ts:60-117): an empty cache loads on demand, concurrent cold callers wait, and a failed
/// load is not cached -- only the caller that started it gets the error, the rest re-check and start.
/// </summary>
public sealed class ModelCatalog
{
    public const string ModelsApiVersion = "2026-08-01";

    private readonly UpstreamDispatcher _dispatcher;
    private readonly IUpstreamBearerSource _bearerSource;
    private Index? _index;
    private Task? _pending;

    public ModelCatalog(UpstreamDispatcher dispatcher, IUpstreamBearerSource bearerSource)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(bearerSource);
        _dispatcher = dispatcher;
        _bearerSource = bearerSource;
    }

    public bool IsLoaded => Volatile.Read(ref _index) is not null;

    public IReadOnlyList<CopilotModel>? Models => Volatile.Read(ref _index)?.Models;

    public IReadOnlySet<string>? ModelIdSet => Volatile.Read(ref _index)?.IdSet;

    /// <summary>Test seam: runs after this caller sees no in-flight load and before it claims one.</summary>
    internal Action? BeforeClaim { get; set; }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Index index = await LoadAsync(cancellationToken);
        Volatile.Write(ref _index, index);
    }

    public async Task<IReadOnlyList<CopilotModel>> GetModelsAsync(
        CancellationToken cancellationToken,
        List<string>? effects = null,
        Action<UpstreamRecoveryRecord>? configureRecovery = null)
    {
        if (Models is { Count: > 0 } cachedModels)
        {
            return cachedModels;
        }

        using UpstreamTimeoutPolicy timeout = _dispatcher.CreateTimeout(cancellationToken);
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (Models is { Count: > 0 } models)
            {
                return models;
            }

            Task? pending = Volatile.Read(ref _pending);
            if (pending is not null)
            {
                await pending.WaitAsync(timeout.Token);
                continue;
            }

            BeforeClaim?.Invoke();

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(ref _pending, completion.Task, null) is not null)
            {
                continue;
            }

            // Another loader may have published between the check above and this claim (ghc-proxy's
            // cacheModels has no such window: it checks and registers the load without an await).
            if (Models is { Count: > 0 } publishedModels)
            {
                Volatile.Write(ref _pending, null);
                completion.TrySetResult();
                return publishedModels;
            }

            try
            {
                Index index = await LoadAsync(cancellationToken, timeout, effects, configureRecovery);
                Volatile.Write(ref _index, index);
                return index.Models;
            }
            finally
            {
                Volatile.Write(ref _pending, null);
                completion.TrySetResult();
            }
        }
    }

    public CopilotModel? FindById(string modelId) =>
        Volatile.Read(ref _index)?.ById.TryGetValue(modelId, out CopilotModel? model) == true ? model : null;

    public string? FindByNormalizedId(string modelId)
    {
        Index? index = Volatile.Read(ref _index);
        if (index is null)
        {
            return null;
        }

        if (index.ById.ContainsKey(modelId))
        {
            return modelId;
        }

        return index.ByNormalizedId.TryGetValue(Normalize(modelId), out string? original) ? original : null;
    }

    public static bool SupportsEndpoint(CopilotModel model, string endpoint)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.SupportedEndpoints?.Contains(endpoint, StringComparer.Ordinal) == true;
    }

    private async Task<Index> LoadAsync(
        CancellationToken cancellationToken,
        UpstreamTimeoutPolicy? timeout = null,
        List<string>? effects = null,
        Action<UpstreamRecoveryRecord>? configureRecovery = null)
    {
        UpstreamRecoveryRecord recovery = _dispatcher.CreateRecovery(null, effects);
        configureRecovery?.Invoke(recovery);
        await using UpstreamExchange exchange = await _dispatcher.SendAsync(
            new UpstreamAttempt(
                _bearerSource,
                HttpMethod.Get,
                "models",
                null,
                null,
                UpstreamRetryClass.EffectFree,
                Recovery: recovery,
                Timeout: timeout,
                ApiVersion: ModelsApiVersion,
                DefaultError: "Failed to get models"),
            cancellationToken);

        CopilotModelsResponse? payload;
        try
        {
            await using Stream stream = await exchange.Response.Content.ReadAsStreamAsync(exchange.Token);
            payload = await JsonSerializer.DeserializeAsync(
                stream,
                CopilotModelsJsonContext.Default.CopilotModelsResponse,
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
            // The deadline may have expired while the catalog was deserialized: report the timeout,
            // never a local catalog error for a body that arrived in time.
            exchange.Token.ThrowIfCancellationRequested();
            throw new ModelCatalogException($"the model catalog is not valid JSON: {ex.Message}");
        }

        Index index;
        try
        {
            index = BuildIndex(payload);
        }
        catch (ModelCatalogException) when (exchange.Token.IsCancellationRequested)
        {
            // An index rejected after the deadline expired is a timeout, not a malformed catalog.
            throw new OperationCanceledException(exchange.Token);
        }

        // Never publish an index built after the deadline expired.
        exchange.Token.ThrowIfCancellationRequested();
        return index;
    }

    private static Index BuildIndex(CopilotModelsResponse? payload)
    {
        if (payload?.Data is null)
        {
            throw new ModelCatalogException("the model catalog has no data array");
        }

        if (payload.Data.Exists(static model => model is null))
        {
            throw new ModelCatalogException("the model catalog has a null entry");
        }

        var byId = new Dictionary<string, CopilotModel>(StringComparer.Ordinal);
        var byNormalizedId = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (CopilotModel model in payload.Data)
        {
            if (model.Id.ValueKind != JsonValueKind.String)
            {
                throw new ModelCatalogException("the model catalog has an entry without a string id");
            }

            string id = ReadCatalogString(model.Id, "an id");
            ValidateCatalogStrings(model.Vendor, "a vendor");
            ValidateCatalogStrings(model.Name, "a name");
            byId[id] = model;

            string normalized = Normalize(id);
            if (!byNormalizedId.ContainsKey(normalized))
            {
                byNormalizedId[normalized] = id;
            }
        }

        return new Index(payload.Data, byId, byNormalizedId, byId.Keys.ToHashSet(StringComparer.Ordinal));
    }

    // STJ accepts a lone surrogate while parsing but throws on the first unescape (`id` here, the raw
    // vendor/name the projection writes later). Unescape both here so a bad catalog becomes a
    // ModelCatalogException instead of poisoning the cache.
    private static string ReadCatalogString(JsonElement value, string description)
    {
        return JsonText.TryReadString(value, out string text) ? text : throw InvalidUtf16(description);
    }

    private static void ValidateCatalogStrings(JsonElement value, string description)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                _ = ReadCatalogString(value, description);
                break;

            case JsonValueKind.Object:
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    if (!JsonText.TryReadName(property, out _))
                    {
                        throw InvalidUtf16(description);
                    }

                    ValidateCatalogStrings(property.Value, description);
                }

                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    ValidateCatalogStrings(item, description);
                }

                break;
        }
    }

    private static ModelCatalogException InvalidUtf16(string description) =>
        new($"the model catalog has {description} that is not valid UTF-16");

    private static string Normalize(string modelId) => modelId.Replace('.', '-');

    private sealed record Index(
        IReadOnlyList<CopilotModel> Models,
        Dictionary<string, CopilotModel> ById,
        Dictionary<string, string> ByNormalizedId,
        HashSet<string> IdSet);
}
