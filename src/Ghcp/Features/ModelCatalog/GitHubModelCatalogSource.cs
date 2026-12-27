using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.JsonText;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.ModelCatalog;

/// <summary>The existing GitHub Copilot <c>GET /models</c> loader, used as the default catalog source.</summary>
internal sealed class GitHubModelCatalogSource : IModelCatalogSource
{
    public async Task<ModelCatalogLoadResult> LoadAsync(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        UpstreamTimeoutPolicy? timeout,
        CancellationToken cancellationToken,
        List<string>? effects = null,
        Action<UpstreamRecoveryRecord>? configureRecovery = null)
    {
        UpstreamRecoveryRecord recovery = dispatcher.CreateRecovery(null, effects);
        configureRecovery?.Invoke(recovery);
        await using UpstreamExchange exchange = await dispatcher.SendAsync(
            new UpstreamAttempt(
                bearerSource,
                HttpMethod.Get,
                "models",
                null,
                null,
                UpstreamRetryClass.EffectFree,
                Recovery: recovery,
                Timeout: timeout,
                ApiVersion: ModelCatalog.ModelsApiVersion,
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

        List<CopilotModel> models;
        try
        {
            models = Validate(payload);
        }
        catch (ModelCatalogException) when (exchange.Token.IsCancellationRequested)
        {
            // An index rejected after the deadline expired is a timeout, not a malformed catalog.
            throw new OperationCanceledException(exchange.Token);
        }

        // Never publish an index built after the deadline expired.
        exchange.Token.ThrowIfCancellationRequested();
        return new ModelCatalogLoadResult(models);
    }

    private static List<CopilotModel> Validate(CopilotModelsResponse? payload)
    {
        if (payload?.Data is null)
        {
            throw new ModelCatalogException("the model catalog has no data array");
        }

        if (payload.Data.Exists(static model => model is null))
        {
            throw new ModelCatalogException("the model catalog has a null entry");
        }

        foreach (CopilotModel model in payload.Data)
        {
            if (model.Id.ValueKind != JsonValueKind.String)
            {
                throw new ModelCatalogException("the model catalog has an entry without a string id");
            }

            _ = ReadCatalogString(model.Id, "an id");
            ValidateCatalogStrings(model.Vendor, "a vendor");
            ValidateCatalogStrings(model.Name, "a name");
        }

        return payload.Data;
    }

    // STJ accepts a lone surrogate while parsing but throws on the first unescape (`id` here, the raw
    // vendor/name the projection writes later). Unescape both here so a bad catalog becomes a
    // ModelCatalogException instead of poisoning the cache.
    private static string ReadCatalogString(JsonElement value, string description) =>
        JsonText.TryReadString(value, out string text) ? text : throw InvalidUtf16(description);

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
}
