using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ModelsList;

public sealed class ModelsListHandler
{
    private readonly ModelCatalogCache _catalog;

    public ModelsListHandler(ModelCatalogCache catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public async Task HandleAsync(HttpContext context)
    {
        try
        {
            IReadOnlyList<CopilotModel> models = await _catalog.GetModelsAsync(context.RequestAborted);
            await ModelsListProjection.WriteAsync(context, models, context.RequestAborted);
        }
        catch (UpstreamFailureException failure)
        {
            await ModelsListProjection.WriteBodyAsync(
                context,
                failure.StatusCode,
                System.Text.Encoding.UTF8.GetBytes(failure.Body),
                failure.RetryAfter);
        }
        catch (ModelCatalogException ex)
        {
            await ModelsListProjection.WriteErrorAsync(context, 500, ex.Message, "error", retryAfter: null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            await ModelsListProjection.WriteErrorAsync(context, 500, ex.Message, "error", retryAfter: null);
        }
    }
}
