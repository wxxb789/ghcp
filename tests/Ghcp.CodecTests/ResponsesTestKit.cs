using System.Net;
using System.Text;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public static class ResponsesTestKit
{
    public const string StandardCatalog = """{"data":[{"id":"gpt-4.1","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"supports":{},"limits":{}}},{"id":"grok-4.5","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["low","medium","high"]},"limits":{}}},{"id":"reasoner-a","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["low","medium","high"]},"limits":{}}},{"id":"chat-only","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{}}}]}""";

    public sealed record PlanResult(OpenAiResponsesRequestFacts Facts, CopilotResponsesPatchPlan Plan);

    public static async Task<ModelResolver> ResolverAsync(string catalogJson, CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(catalogJson, Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await catalog.InitializeAsync(ct);
        return new ModelResolver(CodecRuntimeFixture.Accessor(catalog));
    }

    public static async Task<PlanResult> CreatePlanAsync(
        string body,
        string model,
        bool applyPatch,
        IHeaderDictionary? headers,
        CancellationToken ct,
        string catalogJson = StandardCatalog)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            bytes,
            "application/json",
            applyPatch);
        if (validation.Error is not null)
        {
            throw new InvalidOperationException("validation failed: " + validation.Error.Message);
        }

        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await ResolverAsync(catalogJson, ct);
        ModelResolutionResult resolution = resolver.Resolve(model, ModelResolutionScope.Responses);
        var profile = new ModelProfile(resolution.Model);
        CopilotRequestContext context = CopilotRequestContext.Read(headers ?? new HeaderDictionary());
        return new PlanResult(facts, CopilotResponsesPatchPlan.Build(facts, resolution, profile, context));
    }

    public static async Task<string> RewriteCreateAsync(
        string body,
        string model,
        bool applyPatch,
        IHeaderDictionary? headers,
        CancellationToken ct,
        string catalogJson = StandardCatalog)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            bytes,
            "application/json",
            applyPatch);
        if (validation.Error is not null)
        {
            throw new InvalidOperationException("validation failed: " + validation.Error.Message);
        }

        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await ResolverAsync(catalogJson, ct);
        ModelResolutionResult resolution = resolver.Resolve(model, ModelResolutionScope.Responses);
        var profile = new ModelProfile(resolution.Model);
        CopilotRequestContext context = CopilotRequestContext.Read(headers ?? new HeaderDictionary());
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(facts, resolution, profile, context);
        using var buffer = new JsonRewriteBuffer(Math.Max(256, bytes.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            bytes,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            buffer);
        return Encoding.UTF8.GetString(rewritten.Body.Span);
    }

    public static HeaderDictionary Headers(params (string Name, string Value)[] headers)
    {
        var dictionary = new HeaderDictionary();
        foreach ((string name, string value) in headers)
        {
            dictionary[name] = value;
        }

        return dictionary;
    }
}
