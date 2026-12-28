using Ghcp.Features.AccountRouting;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ProxyErrors;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.Decisions;

/// <summary>
/// Pure model admission for /decisions: lazy catalog load, exact/dash-dot resolution and the
/// native /v1/decisions preference with /v1/systemone fallback and public 400 messages.
/// </summary>
public sealed class DecisionModelAdmission
{
    public const string DecisionsEndpoint = "/v1/decisions";
    public const string SystemOneEndpoint = "/v1/systemone";
    public const string UnresolvedMessage = "The selected model could not be resolved.";
    public const string UnsupportedMessage = "The selected model does not support the decisions endpoint.";

    private readonly AccountRuntimeAccessor _accessor;
    private readonly ModelResolver _resolver;
    private readonly RequestActivityAccessor? _activity;

    public DecisionModelAdmission(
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

    public sealed record AdmissionResult(string ResolvedModelId, bool Native);

    public async Task<AdmissionResult> AdmitAsync(
        DecisionRequest request,
        CancellationToken cancellationToken,
        List<string>? effects = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccountRuntime runtime = _accessor.Current;
        RequestActivityRecorder? recorder = _activity?.Current;
        recorder?.RecordRequestedModel(request.Model);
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

        ModelResolutionResult resolution = _resolver.Resolve(request.Model);
        recorder?.RecordModelMapping(new ObservedModelMapping(
            request.Model,
            resolution.Steps
                .Select(static step => new ObservedModelTransform(step.TagText, step.From, step.To))
                .ToList()));
        if (resolution.Model is null)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest, 400, UnresolvedMessage, Param: "model"));
        }

        if (ModelCatalogCache.SupportsEndpoint(resolution.Model, DecisionsEndpoint))
        {
            return new AdmissionResult(resolution.ResolvedModel, Native: true);
        }

        if (ModelCatalogCache.SupportsEndpoint(resolution.Model, SystemOneEndpoint))
        {
            return new AdmissionResult(resolution.ResolvedModel, Native: false);
        }

        throw new ProxyErrorException(new ProxyError(
            ProxyErrorKind.InvalidRequest, 400, UnsupportedMessage, Param: "model"));
    }
}
