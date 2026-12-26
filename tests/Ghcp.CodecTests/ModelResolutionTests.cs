using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.CodecTests;

public sealed class ModelResolutionTests
{
    private const string CatalogJson = """
        {"data":[
          {"id":"claude-opus-5.5","vendor":"Anthropic","name":"Claude Opus 5.5","supported_endpoints":["/chat/completions","/v1/messages","/responses"],"capabilities":{"supports":{"tool_calls":true},"limits":{"max_output_tokens":32000}}},
          {"id":"claude-sonnet-4.5","supported_endpoints":["/chat/completions"]},
          {"id":"dot.id","supported_endpoints":["/chat/completions"]},
          {"id":"collide-name","supported_endpoints":["/chat/completions"]},
          {"id":"collide.name","supported_endpoints":["/chat/completions"]},
          {"id":"img.model","supported_endpoints":["/v1/images/generations"]},
          {"id":"img-edit","supported_endpoints":["/v1/images/edits"]},
          {"id":"img-both","supported_endpoints":["/v1/images/generations","/v1/images/edits"]},
          {"id":"img-chat","supported_endpoints":["/v1/images/generations","/chat/completions"]},
          {"id":"img-messages","supported_endpoints":["/v1/images/generations","/v1/messages"]},
          {"id":"img-responses","supported_endpoints":["/v1/images/generations","/responses"]}
        ]}
        """;

    private static async Task<(ModelResolver Resolver, ModelCatalog Catalog, CatalogHttpHandler Handler)> CreateAsync(CancellationToken ct, bool initialize = true)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(CatalogJson, Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        if (initialize)
        {
            await catalog.InitializeAsync(ct);
        }

        return (new ModelResolver(CodecRuntimeFixture.Accessor(catalog)), catalog, handler);
    }

    [Test, Timeout(10_000)]
    public async Task ExactCatalogIdResolvesUnchanged(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        ModelResolutionResult result = resolver.Resolve("claude-opus-5.5");
        await Assert.That(result.RequestedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Changed).IsFalse();
        await Assert.That(result.Model).IsNotNull();
    }

    [Test, Timeout(10_000)]
    public async Task DashFormResolvesToDotCatalogId(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        ModelResolutionResult result = resolver.Resolve("claude-opus-5-5");
        await Assert.That(result.RequestedModel).IsEqualTo("claude-opus-5-5");
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Changed).IsTrue();
        await Assert.That(result.Model).IsNotNull();
        await Assert.That(result.Model!.Id.GetString()).IsEqualTo("claude-opus-5.5");
    }

    [Test, Timeout(10_000)]
    public async Task DotFormResolvesToDashCatalogId(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        ModelResolutionResult result = resolver.Resolve("dot.id");
        await Assert.That(result.ResolvedModel).IsEqualTo("dot.id");
        await Assert.That(result.Changed).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ExactIdWinsWhenNormalizedKeysCollide(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        await Assert.That(resolver.Resolve("collide-name").ResolvedModel).IsEqualTo("collide-name");
        await Assert.That(resolver.Resolve("collide.name").ResolvedModel).IsEqualTo("collide.name");
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelIsForwardedUnchangedAndHasNoModel(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        ModelResolutionResult result = resolver.Resolve("unknown-model");
        await Assert.That(result.ResolvedModel).IsEqualTo("unknown-model");
        await Assert.That(result.Changed).IsFalse();
        await Assert.That(result.Model).IsNull();
    }

    [Test, Timeout(10_000)]
    public async Task UnloadedCatalogDoesNotFetchOnTheRequestPath(CancellationToken ct)
    {
        (ModelResolver resolver, ModelCatalog catalog, CatalogHttpHandler handler) = await CreateAsync(ct, initialize: false);
        ModelResolutionResult result = resolver.Resolve("claude-opus-5.5");
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Changed).IsFalse();
        await Assert.That(result.Model).IsNull();
        await Assert.That(catalog.IsLoaded).IsFalse();
        await Assert.That(handler.Calls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task CatalogLimitsAreReadFromTheResolvedModel(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        ModelResolutionResult result = resolver.Resolve("claude-opus-5-5");
        JsonElement limit = result.Model!.Capabilities!.Limits!.MaxOutputTokens;
        await Assert.That(limit.ValueKind).IsEqualTo(JsonValueKind.Number);
        await Assert.That(limit.GetInt32()).IsEqualTo(32000);
    }

    [Test, Timeout(10_000)]
    public async Task ImageOnlyGenerationEndpointIsDetected(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        await Assert.That(ModelResolver.IsImageOnly(resolver.Resolve("img.model").Model)).IsTrue();
        await Assert.That(ModelResolver.IsImageOnly(resolver.Resolve("img-edit").Model)).IsTrue();
        await Assert.That(ModelResolver.IsImageOnly(resolver.Resolve("img-both").Model)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ImageOnlyIsResolvedThroughDashDotBeforeTheCheck(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        ModelResolutionResult result = resolver.Resolve("img-model");
        await Assert.That(result.ResolvedModel).IsEqualTo("img.model");
        await Assert.That(ModelResolver.IsImageOnly(result.Model)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task AnyTextEndpointDisablesImageOnly(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        await Assert.That(ModelResolver.IsImageOnly(resolver.Resolve("img-chat").Model)).IsFalse();
        await Assert.That(ModelResolver.IsImageOnly(resolver.Resolve("img-messages").Model)).IsFalse();
        await Assert.That(ModelResolver.IsImageOnly(resolver.Resolve("img-responses").Model)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelsWithoutImageEndpointsAndNullModelsAreNotImageOnly(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        await Assert.That(ModelResolver.IsImageOnly(null)).IsFalse();
        await Assert.That(ModelResolver.IsImageOnly(resolver.Resolve("claude-sonnet-4.5").Model)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SupportsEndpointIsExactAndOrdinal(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        CopilotModel model = resolver.Resolve("claude-opus-5.5").Model!;
        await Assert.That(ModelCatalog.SupportsEndpoint(model, "/chat/completions")).IsTrue();
        await Assert.That(ModelCatalog.SupportsEndpoint(model, "/v1/messages")).IsTrue();
        await Assert.That(ModelCatalog.SupportsEndpoint(model, "/responses")).IsTrue();
        await Assert.That(ModelCatalog.SupportsEndpoint(model, "/CHAT/COMPLETIONS")).IsFalse();
        await Assert.That(ModelCatalog.SupportsEndpoint(model, "/images")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ResolverRejectsNullRequestedModel(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        ArgumentNullException? caught = null;
        try
        {
            resolver.Resolve(null!);
        }
        catch (ArgumentNullException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelWithoutCapabilitiesHasNullLimits(CancellationToken ct)
    {
        (ModelResolver resolver, _, _) = await CreateAsync(ct);
        CopilotModel model = resolver.Resolve("claude-sonnet-4.5").Model!;
        await Assert.That(model.Capabilities).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
