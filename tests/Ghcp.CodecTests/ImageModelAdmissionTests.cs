using System.Net;
using System.Text;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.ImagesGenerations;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.ProxyErrors;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ImageModelAdmissionTests
{
    private const string CatalogJson = """
        {"data":[
          {"id":"img-gen","supported_endpoints":["/v1/images/generations"]},
          {"id":"img-edit","supported_endpoints":["/v1/images/edits"]},
          {"id":"img-both","supported_endpoints":["/v1/images/generations","/v1/images/edits"]},
          {"id":"img.dot","supported_endpoints":["/v1/images/edits"]},
          {"id":"img-chat","supported_endpoints":["/chat/completions"]}
        ]}
        """;

    private static async Task<(ImagesModelAdmission Admission, CatalogHttpHandler Handler, ModelCatalogCache Catalog)> CreateAsync(
        bool initialize,
        CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(CatalogJson, Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalogCache(
            new Ghcp.Features.UpstreamDispatch.UpstreamDispatcher(
                new CatalogHttpClientFactory(handler), "1.104.3", new Microsoft.Extensions.Time.Testing.FakeTimeProvider()),
            new CatalogBearerSource());
        if (initialize)
        {
            await catalog.InitializeAsync(ct);
        }

        AccountRuntimeAccessor accessor = CodecRuntimeFixture.Accessor(catalog);
        var admission = new ImagesModelAdmission(accessor, new ModelResolver(accessor));
        return (admission, handler, catalog);
    }

    private static async Task<ProxyError> RequireErrorAsync(
        ImagesModelAdmission admission,
        string model,
        string endpoint,
        CancellationToken ct)
    {
        try
        {
            _ = await admission.AdmitAsync(model, endpoint, ct);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected a model admission error");
    }

    [Test]
    public async Task GenerationAdvertisedAccepted(CancellationToken ct)
    {
        (ImagesModelAdmission admission, _, _) = await CreateAsync(true, ct);
        await Assert.That(await admission.AdmitAsync("img-gen", "/v1/images/generations", ct)).IsEqualTo("img-gen");
    }

    [Test]
    public async Task GenerationMissingRejected(CancellationToken ct)
    {
        (ImagesModelAdmission admission, _, _) = await CreateAsync(true, ct);
        ProxyError error = await RequireErrorAsync(admission, "img-edit", "/v1/images/generations", ct);
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Param).IsEqualTo("model");
        await Assert.That(error.Message).IsEqualTo("The selected model does not advertise /v1/images/generations.");
    }

    [Test]
    public async Task EditAdvertisedAccepted(CancellationToken ct)
    {
        (ImagesModelAdmission admission, _, _) = await CreateAsync(true, ct);
        await Assert.That(await admission.AdmitAsync("img-edit", "/v1/images/edits", ct)).IsEqualTo("img-edit");
    }

    [Test]
    public async Task EditMissingRejected(CancellationToken ct)
    {
        (ImagesModelAdmission admission, _, _) = await CreateAsync(true, ct);
        ProxyError error = await RequireErrorAsync(admission, "img-gen", "/v1/images/edits", ct);
        await Assert.That(error.Message).IsEqualTo("The selected model does not advertise /v1/images/edits.");
        await Assert.That(error.Param).IsEqualTo("model");
    }

    [Test]
    public async Task EditOmittedModelSkipsCatalog(CancellationToken ct)
    {
        (ImagesModelAdmission admission, CatalogHttpHandler handler, ModelCatalogCache catalog) = await CreateAsync(false, ct);
        string? resolved = await admission.AdmitAsync(null, "/v1/images/edits", ct);
        await Assert.That(resolved).IsNull();
        await Assert.That(handler.Calls).IsEqualTo(0);
        await Assert.That(catalog.IsLoaded).IsFalse();
    }

    [Test]
    public async Task EditNullModelSkipsCatalog(CancellationToken ct)
    {
        (ImagesModelAdmission admission, CatalogHttpHandler handler, ModelCatalogCache catalog) = await CreateAsync(false, ct);
        string? resolved = await admission.AdmitAsync(null, "/v1/images/edits", ct);
        await Assert.That(resolved).IsNull();
        await Assert.That(handler.Calls).IsEqualTo(0);
        await Assert.That(catalog.IsLoaded).IsFalse();
    }

    [Test]
    public async Task EndpointMissingMessageNamesRequestedEndpoint(CancellationToken ct)
    {
        (ImagesModelAdmission admission, _, _) = await CreateAsync(true, ct);
        ProxyError error = await RequireErrorAsync(admission, "img-chat", "/v1/images/edits", ct);
        await Assert.That(error.Message).IsEqualTo("The selected model does not advertise /v1/images/edits.");
        await Assert.That(error.Message.Contains("/v1/images/edits", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task DashDotAliasResolvesBeforeAdmission(CancellationToken ct)
    {
        (ImagesModelAdmission admission, _, _) = await CreateAsync(true, ct);
        await Assert.That(await admission.AdmitAsync("img-dot", "/v1/images/edits", ct)).IsEqualTo("img.dot");
    }
}
