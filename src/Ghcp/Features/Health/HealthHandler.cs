using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.ModelCatalog;
using Ghcp.Kernel.GhcpVersion;
using Ghcp.Kernel.UpstreamCredentials;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.Health;

public sealed class HealthHandler
{
    private readonly AccountRuntimeAccessor _accessor;

    public HealthHandler(AccountRuntimeAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
    }

    public static string Version => GhcpVersion.Informational;

    public async Task HandleAsync(HttpContext context)
    {
        AccountRuntime runtime = _accessor.Current;
        IUpstreamBearerSource bearerSource = runtime.Bearer;
        ModelCatalogCache catalog = runtime.Catalog;
        var buffer = new ArrayBufferWriter<byte>(160);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("status", "ok");
            writer.WriteBoolean("copilotToken", bearerSource.CurrentToken is not null);
            writer.WriteBoolean("modelsLoaded", catalog.IsLoaded);
            writer.WriteString("version", Version);
            writer.WriteEndObject();
        }

        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }
}
