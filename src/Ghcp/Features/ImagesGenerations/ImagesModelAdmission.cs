using Ghcp.Features.AccountRouting;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ImagesGenerations;

/// <summary>
/// The single image model gate: resolve a present model against the loaded catalog (loading it once
/// if empty), check the requested endpoint and return the resolved id. A missing or null edit model
/// skips the catalog, resolution, gate and rewrite entirely.
/// </summary>
public sealed class ImagesModelAdmission
{
    private readonly AccountRuntimeAccessor _accessor;
    private readonly ModelResolver _resolver;
    private readonly RequestActivityAccessor? _activity;

    public ImagesModelAdmission(
        AccountRuntimeAccessor accessor,
        ModelResolver resolver,
        RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(resolver);
        _accessor = accessor;
        _resolver = resolver;
        _activity = activity;
    }

    public async Task<string?> AdmitAsync(
        string? model,
        string endpoint,
        CancellationToken cancellationToken,
        List<string>? effects = null)
    {
        if (model is null)
        {
            return null;
        }

        AccountRuntime runtime = _accessor.Current;
        RequestActivityRecorder? recorder = _activity?.Current;
        if (runtime.Catalog.Models is not { Count: > 0 })
        {
            await runtime.Catalog.GetModelsAsync(
                cancellationToken,
                effects,
                recovery =>
                {
                    if (recorder is null)
                    {
                        return;
                    }

                    recovery.AccountName = recorder.AccountName;
                    recovery.CallerRequestId = recorder.CallerRequestId;
                });
        }

        recorder?.RecordRequestedModel(model);
        ModelResolutionResult resolution = _resolver.Resolve(model);
        recorder?.RecordModelMapping(new ObservedModelMapping(
            model,
            resolution.Steps
                .Select(static step => new ObservedModelTransform(step.TagText, step.From, step.To))
                .ToList()));
        if (resolution.Model is null)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest, 400, "The selected model could not be resolved.", Param: "model"));
        }

        if (!ModelCatalogCache.SupportsEndpoint(resolution.Model, endpoint))
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest, 400, $"The selected model does not advertise {endpoint}.", Param: "model"));
        }

        return resolution.ResolvedModel;
    }
}
