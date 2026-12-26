using Ghcp.Features.AccountRouting;
using Ghcp.Features.ModelCatalog;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.ProxyErrors;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelsList;

public sealed class ModelsListHandler
{
    private readonly ModelCatalogCache? _catalog;
    private readonly IRequestGuard? _guard;
    private readonly AccountRuntimeAccessor? _accessor;

    public ModelsListHandler(ModelCatalogCache catalog, IRequestGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _guard = guard;
    }

    public ModelsListHandler(AccountRuntimeAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
    }

    public async Task HandleAsync(HttpContext context)
    {
        AccountRuntime? runtime = _accessor?.Current;
        ModelCatalogCache catalog = runtime?.Catalog ?? _catalog!;
        IRequestGuard? guard = runtime?.Guard ?? _guard;
        try
        {
            if (guard is not null)
            {
                await guard.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted);
            }

            IReadOnlyList<CopilotModel> models = await catalog.GetModelsAsync(context.RequestAborted);
            await ModelsListProjection.WriteAsync(context, models, context.RequestAborted);
        }
        catch (Exception ex)
        {
            if (context.RequestAborted.IsCancellationRequested)
            {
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
            byte[] body = error.UpstreamBody ?? ProxyErrorBody.Encode(error, ProxyErrorBody.TypeFor(error));
            await ModelsListProjection.WriteBodyAsync(context, error.HttpStatus, body, error.RetryAfter);
        }
    }
}
