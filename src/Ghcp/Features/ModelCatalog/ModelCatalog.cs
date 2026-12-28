using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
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
    private readonly IModelCatalogSource _source;
    private Index? _index;
    private Task? _pending;

    public ModelCatalog(UpstreamDispatcher dispatcher, IUpstreamBearerSource bearerSource)
        : this(dispatcher, bearerSource, new GitHubModelCatalogSource())
    {
    }

    public ModelCatalog(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        IModelCatalogSource source)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(bearerSource);
        ArgumentNullException.ThrowIfNull(source);
        _dispatcher = dispatcher;
        _bearerSource = bearerSource;
        _source = source;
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

    /// <summary>Publishes a preloaded catalog (for example a target's static fallback).</summary>
    public void Publish(IReadOnlyList<CopilotModel> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        Volatile.Write(ref _index, BuildIndex(models));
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
        ModelCatalogLoadResult result = await _source.LoadAsync(
            _dispatcher,
            _bearerSource,
            timeout,
            cancellationToken,
            effects,
            configureRecovery is null ? null : new ModelCatalogRecovery(configureRecovery));
        return BuildIndex(result.Models);
    }

    private static Index BuildIndex(IReadOnlyList<CopilotModel> models)
    {
        var byId = new Dictionary<string, CopilotModel>(StringComparer.Ordinal);
        var byNormalizedId = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (CopilotModel model in models)
        {
            string id = model.Id.GetString() ?? string.Empty;
            byId[id] = model;

            string normalized = Normalize(id);
            if (!byNormalizedId.ContainsKey(normalized))
            {
                byNormalizedId[normalized] = id;
            }
        }

        return new Index(models, byId, byNormalizedId, byId.Keys.ToHashSet(StringComparer.Ordinal));
    }

    private static string Normalize(string modelId) => modelId.Replace('.', '-');

    private sealed record Index(
        IReadOnlyList<CopilotModel> Models,
        Dictionary<string, CopilotModel> ById,
        Dictionary<string, string> ByNormalizedId,
        HashSet<string> IdSet);
}
