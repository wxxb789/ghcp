using System.Net;
using System.Text;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.Decisions;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ProxyErrors;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsModelAdmissionTests
{
    private const string CatalogJson = """
        {"data":[
          {"id":"model-native","supported_endpoints":["/v1/decisions"]},
          {"id":"model-systemone","supported_endpoints":["/v1/systemone"]},
          {"id":"model-both","supported_endpoints":["/v1/decisions","/v1/systemone"]},
          {"id":"model-neither","supported_endpoints":["/chat/completions"]},
          {"id":"model.dot","supported_endpoints":["/v1/decisions"]}
        ]}
        """;

    private static DecisionRequest Request(string model, int questionCount = 1)
    {
        var questions = new List<DecisionQuestion>(questionCount);
        for (int index = 0; index < questionCount; index++)
        {
            questions.Add(new DecisionQuestion(
                DecisionQuestion.QuestionKind.Predicate, null, "q", null));
        }

        return new DecisionRequest(
            model, true, "x", null, new DecisionQuestionSet(questions),
            null, null, false, null, null);
    }

    private static async Task<(DecisionModelAdmission Admission, CatalogHttpHandler Handler, ModelCatalogCache Catalog)> CreateAsync(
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
        var admission = new DecisionModelAdmission(accessor, new ModelResolver(accessor));
        return (admission, handler, catalog);
    }

    private static async Task<ProxyError> RequireErrorAsync(
        DecisionModelAdmission admission,
        string model,
        CancellationToken ct)
    {
        try
        {
            _ = await admission.AdmitAsync(Request(model), ct);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected a model admission error");
    }

    [Test]
    public async Task NativeEndpointPreferredWhenBothAdvertised(CancellationToken ct)
    {
        (DecisionModelAdmission admission, _, _) = await CreateAsync(true, ct);
        DecisionModelAdmission.AdmissionResult result = await admission.AdmitAsync(Request("model-both"), ct);
        await Assert.That(result.Native).IsTrue();
        await Assert.That(result.ResolvedModelId).IsEqualTo("model-both");
    }

    [Test]
    public async Task SystemOneFallbackWhenNativeMissing(CancellationToken ct)
    {
        (DecisionModelAdmission admission, _, _) = await CreateAsync(true, ct);
        DecisionModelAdmission.AdmissionResult result = await admission.AdmitAsync(Request("model-systemone"), ct);
        await Assert.That(result.Native).IsFalse();
        await Assert.That(result.ResolvedModelId).IsEqualTo("model-systemone");
    }

    [Test]
    public async Task NeitherEndpointRejectedMessage(CancellationToken ct)
    {
        (DecisionModelAdmission admission, _, _) = await CreateAsync(true, ct);
        ProxyError error = await RequireErrorAsync(admission, "model-neither", ct);
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Param).IsEqualTo("model");
        await Assert.That(error.Message).IsEqualTo("The selected model does not support the decisions endpoint.");
    }

    [Test]
    public async Task MissingCatalogModelRejected(CancellationToken ct)
    {
        (DecisionModelAdmission admission, _, _) = await CreateAsync(true, ct);
        ProxyError error = await RequireErrorAsync(admission, "missing-model", ct);
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Param).IsEqualTo("model");
        await Assert.That(error.Message).IsEqualTo("The selected model could not be resolved.");
    }

    [Test]
    public async Task CatalogLoadsWhenCacheEmpty(CancellationToken ct)
    {
        (DecisionModelAdmission admission, CatalogHttpHandler handler, ModelCatalogCache catalog) =
            await CreateAsync(false, ct);
        DecisionModelAdmission.AdmissionResult result = await admission.AdmitAsync(Request("model-native"), ct);
        await Assert.That(result.Native).IsTrue();
        await Assert.That(handler.Calls).IsEqualTo(1);
        await Assert.That(catalog.IsLoaded).IsTrue();
    }

    [Test]
    public async Task NativeAllowsAboveSystemOneQuestionLimit(CancellationToken ct)
    {
        (DecisionModelAdmission admission, _, _) = await CreateAsync(true, ct);
        DecisionModelAdmission.AdmissionResult result =
            await admission.AdmitAsync(Request("model-both", 300), ct);
        await Assert.That(result.Native).IsTrue();
        await Assert.That(result.ResolvedModelId).IsEqualTo("model-both");
    }

    [Test]
    public async Task EndpointAdmissionUsesResolvedModelId(CancellationToken ct)
    {
        (DecisionModelAdmission admission, _, _) = await CreateAsync(true, ct);
        DecisionModelAdmission.AdmissionResult result = await admission.AdmitAsync(Request("model-dot"), ct);
        await Assert.That(result.ResolvedModelId).IsEqualTo("model.dot");
        await Assert.That(result.Native).IsTrue();
    }
}
