using Ghcp.Features.AccountRouting;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.ProxyErrors;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelsList;

public sealed class ModelsListHandler
{
    private readonly AccountRuntimeAccessor _accessor;
    private readonly RequestActivityAccessor? _activity;

    public ModelsListHandler(AccountRuntimeAccessor accessor, RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
        _activity = activity;
    }

    public async Task HandleAsync(HttpContext context)
    {
        AccountRuntime runtime = _accessor.Current;
        ModelCatalogCache catalog = runtime.Catalog;
        IRequestGuard? guard = runtime.Guard;
        RequestActivityRecorder? recorder = _activity?.Current;
        var effects = new List<string>();
        try
        {
            if (guard is not null)
            {
                await guard.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted);
            }

            IReadOnlyList<CopilotModel> models = await catalog.GetModelsAsync(
                context.RequestAborted,
                effects,
                recovery =>
                {
                    recovery.AccountName = recorder?.AccountName;
                    recovery.CallerRequestId = recorder?.CallerRequestId;
                });
            await ModelsListProjection.WriteAsync(context, models, context.RequestAborted);
        }
        catch (Exception ex)
        {
            recorder?.RecordEffects(effects);
            if (context.RequestAborted.IsCancellationRequested)
            {
                recorder?.MarkAborted();
                return;
            }

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            ProxyError error = ex is ModelCatalogException
                ? ProxyError.Internal(ex.Message)
                : ProxyErrorMapping.Map(ex)!;
            recorder?.RecordError(RequestErrorSanitizer.SanitizeObservedError(ex, "HTTP", error.HttpStatus));
            byte[] body = error.UpstreamBody ?? ProxyErrorBody.Encode(error, ProxyErrorBody.TypeFor(error));
            await ModelsListProjection.WriteBodyAsync(context, error.HttpStatus, body, error.RetryAfter);
            return;
        }

        recorder?.RecordEffects(effects);
    }
}
