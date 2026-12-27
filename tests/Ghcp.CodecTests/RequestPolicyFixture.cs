using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

internal static class RequestPolicyFixture
{
    internal static string DirectoryPath => FixtureJson.FixtureDirectory("ModelRoutingPolicy", "RequestPolicies");

    internal static JsonElement Read(string fileName) =>
        JsonElement.Parse(
            File.ReadAllText(Path.Combine(DirectoryPath, fileName), Encoding.UTF8),
            new JsonDocumentOptions { MaxDepth = 1032 });

    internal static RequestPolicyOptions Policies(JsonElement fixtureCase)
    {
        if (!fixtureCase.TryGetProperty("policies", out JsonElement policy)
            || policy.ValueKind != JsonValueKind.Object)
        {
            return RequestPolicyOptions.Default;
        }

        return ParsePolicies(policy);
    }

    internal static RequestPolicyOptions ParsePolicies(JsonElement policy)
    {
        var efforts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (policy.TryGetProperty("modelReasoningEfforts", out JsonElement effortMap)
            && effortMap.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in effortMap.EnumerateObject())
            {
                efforts[property.Name] = property.Value.GetString()!;
            }
        }

        string[] models = policy.TryGetProperty("responsesApiContextManagementModels", out JsonElement modelList)
            ? [.. modelList.EnumerateArray().Select(static item => item.GetString()!)]
            : [];
        var rules = new List<ResponseParameterFilterRule>();
        if (policy.TryGetProperty("responsesApiParameterFilters", out JsonElement ruleList)
            && ruleList.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement rule in ruleList.EnumerateArray())
            {
                rules.Add(new ResponseParameterFilterRule(
                    [.. rule.GetProperty("models").EnumerateArray().Select(static item => item.GetString()!)],
                    [.. rule.GetProperty("params").EnumerateArray().Select(static item => item.GetString()!)]));
            }
        }

        return new RequestPolicyOptions
        {
            AcceptToolReference = policy.TryGetProperty("acceptToolReference", out JsonElement accept)
                && accept.GetBoolean(),
            ModelReasoningEfforts = efforts,
            ResponsesApiAutoCompactInput = policy.TryGetProperty("responsesApiAutoCompactInput", out JsonElement compact)
                && compact.GetBoolean(),
            ResponsesApiAutoContextManagement =
                policy.TryGetProperty("responsesApiAutoContextManagement", out JsonElement context)
                && context.GetBoolean(),
            ResponsesApiContextManagementModels = models,
            ResponsesApiParameterFilters = rules,
            ResponsesApiParameterFiltersReplaceDefault =
                policy.TryGetProperty("responsesApiParameterFiltersReplaceDefault", out JsonElement replace)
                && replace.GetBoolean(),
        };
    }

    internal static async Task<ModelProfile> ProfileAsync(
        JsonElement catalog,
        string modelId,
        CancellationToken ct)
    {
        Ghcp.Features.ModelCatalog.ModelCatalog modelCatalog =
            await ModelRoutingFixture.CreateCatalogAsync(catalog, ct);
        ModelResolutionResult resolution = new ModelResolver(CodecRuntimeFixture.Accessor(modelCatalog))
            .Resolve(modelId, ModelResolutionScope.Responses);
        return new ModelProfile(resolution.Model, resolution.Reason);
    }

    internal static async Task<(
        ConversationRequest Request,
        AnthropicMessagesRequestFacts Facts,
        RequestBufferLease Lease)> DecodeAsync(
        byte[] body,
        bool acceptToolReference,
        string resolvedModel,
        CancellationToken ct)
    {
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            body,
            "application/json",
            acceptToolReference);
        if (validation.Error is not null || validation.Facts is null)
        {
            throw new InvalidOperationException("fixture request is invalid: " + validation.Error?.Message);
        }

        RequestBufferLease lease = await LeaseAsync(body, ct);
        ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
            lease,
            validation.Facts,
            resolvedModel,
            CopilotRequestContext.Read(new Microsoft.AspNetCore.Http.HeaderDictionary()));
        return (request, validation.Facts, lease);
    }

    internal static async Task<RequestBufferLease> LeaseAsync(byte[] body, CancellationToken ct)
    {
        PipeReader pipe = PipeReader.Create(new MemoryStream(body), new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            return await RequestBufferLease.ReadAsync(pipe, ct);
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    internal static async Task<(
        OpenAiResponsesRequestFacts Facts,
        CopilotResponsesPatchPlan Plan,
        string Rewritten)> PlanPassthroughAsync(
        JsonElement body,
        string modelId,
        JsonElement catalog,
        RequestPolicyOptions policies,
        CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body.GetRawText());
        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            bytes,
            "application/json",
            useFunctionApplyPatch: true);
        if (validation.Error is not null || validation.Facts is null)
        {
            throw new InvalidOperationException("fixture request is invalid: " + validation.Error?.Message);
        }

        OpenAiResponsesRequestFacts facts = validation.Facts;
        Ghcp.Features.ModelCatalog.ModelCatalog modelCatalog =
            await ModelRoutingFixture.CreateCatalogAsync(catalog, ct);
        ModelResolver resolver = new(CodecRuntimeFixture.Accessor(modelCatalog));
        ModelResolutionResult resolution = resolver.Resolve(modelId, ModelResolutionScope.Responses);
        ModelProfile profile = new(resolution.Model, resolution.Reason);
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(
            facts,
            resolution,
            profile,
            new CopilotRequestContext(),
            policies);
        string rewritten = await RewriteBothAsync(bytes, plan.RequestOps, facts.GenericFacts);
        return (facts, plan, rewritten);
    }

    internal static async Task<(
        OpenAiResponsesRequestFacts Facts,
        CopilotResponsesPatchPlan Plan,
        string Rewritten)> PlanInputTokensAsync(
        JsonElement body,
        RequestPolicyOptions policies,
        CancellationToken ct)
    {
        _ = policies;
        byte[] bytes = Encoding.UTF8.GetBytes(body.GetRawText());
        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            bytes,
            "application/json",
            useFunctionApplyPatch: true,
            inputTokensMode: true);
        if (validation.Error is not null || validation.Facts is null)
        {
            throw new InvalidOperationException("fixture request is invalid: " + validation.Error?.Message);
        }

        OpenAiResponsesRequestFacts facts = validation.Facts;
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.BuildInputTokens(facts);
        string rewritten = await RewriteBothAsync(bytes, plan.RequestOps, facts.GenericFacts);
        return (facts, plan, rewritten);
    }

    internal static async Task<(
        CopilotResponsesEncodedRequest Encoded,
        CopilotResponsesPatchPlan Plan,
        string Rewritten)> PlanTranslatedAsync(
        JsonElement messagesBody,
        string modelId,
        JsonElement catalog,
        RequestPolicyOptions policies,
        CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(messagesBody.GetRawText());
        (ConversationRequest request, AnthropicMessagesRequestFacts _, RequestBufferLease lease) =
            await DecodeAsync(bytes, acceptToolReference: true, modelId, ct);
        ModelProfile profile = await ProfileAsync(catalog, modelId, ct);
        using (lease)
        {
            CopilotResponsesEncodedRequest encoded = CopilotResponsesRequestEncoder.Encode(request, profile, policies);
            CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.BuildTranslated(
                encoded.Facts,
                profile,
                new CopilotRequestContext(),
                policies);
            string rewritten = await RewriteBothAsync(
                encoded.Body,
                plan.RequestOps,
                plan.PatchFacts ?? encoded.Facts.CompactionFacts);
            return (encoded, plan, rewritten);
        }
    }

    internal static async Task<string> RewriteBothAsync(
        ReadOnlyMemory<byte> source,
        IReadOnlyList<JsonRewriteOp> ops,
        RequestFacts facts)
    {
        using var buffer = new JsonRewriteBuffer(Math.Max(256, source.Length + 64));
        JsonRewriteResult streaming = JsonStreamRewriter.RewriteInto(
            source,
            ops,
            facts,
            headers: null,
            buffer);
        string streamingText = Encoding.UTF8.GetString(streaming.Body.Span);

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(source, rejectDuplicateKeys: false);
        if (!parsed.Success || parsed.Root is null)
        {
            throw new InvalidOperationException("fixture body is not valid JSON");
        }

        JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(
            parsed.Root,
            source,
            parsed.HadBom,
            ops,
            facts);
        string domText = Encoding.UTF8.GetString(dom.Body.Span);
        if (!FixtureJson.CanonicalEqual(JsonElement.Parse(streamingText), JsonElement.Parse(domText)))
        {
            throw new InvalidDataException($"streaming and DOM rewrites differ: {streamingText} vs {domText}");
        }

        return streamingText;
    }

}
