using Ghcp.Features.ModelCatalog;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.ProxyErrors;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelsList;

public sealed class ModelsListHandler
{
    private readonly ModelCatalogCache _catalog;
    private readonly IRequestGuard? _guard;

    public ModelsListHandler(ModelCatalogCache catalog, IRequestGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _guard = guard;
    }

    public async Task HandleAsync(HttpContext context)
    {
        try
        {
            if (_guard is not null)
            {
                await _guard.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted);
            }

            IReadOnlyList<CopilotModel> models = await _catalog.GetModelsAsync(context.RequestAborted);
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
