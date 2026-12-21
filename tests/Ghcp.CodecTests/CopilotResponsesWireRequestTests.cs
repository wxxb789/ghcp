using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class CopilotResponsesWireRequestTests
{
    private static readonly HashSet<string> AllowedDeltaIds =
    [
        "legacy-upgrade",
        "deprecated-dropped",
        "responses-schema-annotation-scope",
        "responses-duplicate-keys",
        "responses-invalid-utf8",
        "responses-content-type",
        "responses-response-bytes",
        "responses-sse-multiline",
        "diagnostic-headers",
        "queue-pending",
        "runtime-error-message",
    ];

    public static IEnumerable<string> CaseNames()
    {
        string directory = FixtureJson.FixtureDirectory("CopilotResponsesWire");
        foreach (string path in Directory.GetFiles(directory, "*.in.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".in.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestFixtureMatchesOracle(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotResponsesWire");
        byte[] requestBody = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        bool applyPatch = meta.RootElement.GetProperty("applyPatch").GetBoolean();
        int oracleStatus = meta.RootElement.GetProperty("oracleStatus").GetInt32();

        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            requestBody,
            "application/json",
            applyPatch);
        await Assert.That(validation.Error).IsNull().Because(caseName);
        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await CreateResolverAsync(meta.RootElement, ct);
        ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Responses);
        var profile = new ModelProfile(resolution.Model);
        Dictionary<string, string> inbound = ReadHeaders(meta.RootElement.GetProperty("inboundHeaders"));
        CopilotRequestContext context = CopilotRequestContext.Read(BuildHeaderDictionary(inbound));

        if (oracleStatus != 200)
        {
            PassthroughDecision decision = PassthroughDecision.Decide(
                ClientProtocol.OpenAiResponses,
                [UpstreamWire.CopilotResponses],
                facts.GenericFacts,
                profile);
            ProxyErrorException? rejection = null;
            try
            {
                _ = CopilotResponsesPatchPlan.Build(facts, resolution, profile, context);
                if (decision.Rejection is { } error)
                {
                    throw new ProxyErrorException(error);
                }
            }
            catch (ProxyErrorException ex)
            {
                rejection = ex;
            }

            await Assert.That(rejection).IsNotNull().Because(caseName);
            await Assert.That(rejection!.Error.HttpStatus).IsEqualTo(oracleStatus).Because(caseName);
            string actualError = Encoding.UTF8.GetString(OpenAiErrorEncoder.Encode(rejection.Error));
            string expectedError = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.json"), ct);
            await Assert.That(FixtureJson.CanonicalEqual(actualError, expectedError))
                .IsTrue()
                .Because($"{caseName}: actual {actualError} expected {expectedError}");
            return;
        }

        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(facts, resolution, profile, context);

        using var buffer = new JsonRewriteBuffer(Math.Max(256, requestBody.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            requestBody,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            buffer);
        string actual = Encoding.UTF8.GetString(rewritten.Body.Span);
        string expected = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".out.responses.json"), ct);
        await Assert.That(FixtureJson.CanonicalEqual(actual, expected))
            .IsTrue()
            .Because($"{caseName}: actual {actual} expected {expected}");

        Dictionary<string, string> actualHeaders = new(plan.Headers, StringComparer.Ordinal);
        var expectedHeaders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in meta.RootElement.GetProperty("expectedHeaders").EnumerateObject())
        {
            expectedHeaders[property.Name] = property.Value.GetString()!;
        }

        await Assert.That(actualHeaders.Count).IsEqualTo(expectedHeaders.Count).Because(caseName);
        foreach ((string name, string value) in expectedHeaders)
        {
            await Assert.That(actualHeaders.TryGetValue(name, out string? actualValue)).IsTrue().Because($"{caseName}: {name}");
            await Assert.That(actualValue).IsEqualTo(value).Because($"{caseName}: {name}");
        }

        var expectedEffects = meta.RootElement.GetProperty("expectedEffects").EnumerateArray()
            .Select(static item => item.GetString()!)
            .Order(StringComparer.Ordinal)
            .ToList();
        var actualEffects = plan.Effects.Order(StringComparer.Ordinal).ToList();
        await Assert.That(string.Join("\n", actualEffects)).IsEqualTo(string.Join("\n", expectedEffects)).Because(caseName);

        JsonElement oracle = JsonElement.Parse(await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.json"), ct));
        JsonElement patched = FixtureJson.ApplyDeltaPatches(oracle, meta.RootElement.GetProperty("deltas"));
        await Assert.That(FixtureJson.CanonicalEqual(patched, JsonElement.Parse(expected))).IsTrue().Because(caseName);
    }

    [Test, Timeout(10_000)]
    public async Task MarkerRemovedPartDoesNotTriggerRemoteImageOrVision(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":[{"type":"message","role":"user","content":[{"type":"input_text","text":"keep"},{"type":"input_text","text":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}","content":[{"type":"input_image","file_id":"file_1"}],"extra":{"type":"input_image","image_url":"https://example.test/x.png"}}]}]}
            """;

        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(
            body,
            "gpt-4.1",
            true,
            null,
            ct);

        await Assert.That(result.Facts.RemoteImageHit).IsFalse();
        await Assert.That(result.Facts.Vision).IsFalse();
        await Assert.That(result.Facts.Marker).IsNotNull();
        await Assert.That(result.Plan.Headers.ContainsKey("copilot-vision-request")).IsFalse();

        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement content = document.RootElement.GetProperty("input")[0].GetProperty("content");
        await Assert.That(content.GetArrayLength()).IsEqualTo(1);
        await Assert.That(content[0].GetProperty("text").GetString()).IsEqualTo("keep");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FixtureSetIsCompleteAndUsesAllowedDeltas(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotResponsesWire");
        List<string> cases = CaseNames().ToList();
        await Assert.That(cases.Count).IsGreaterThanOrEqualTo(40);
        foreach (string caseName in cases)
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            int oracleStatus = meta.RootElement.GetProperty("oracleStatus").GetInt32();
            await Assert.That(oracleStatus is 200 or 400).IsTrue().Because(caseName);
            foreach (JsonElement delta in meta.RootElement.GetProperty("deltas").EnumerateArray())
            {
                string id = delta.GetProperty("id").GetString()!;
                await Assert.That(AllowedDeltaIds.Contains(id)).IsTrue().Because($"{caseName}: {id}");
            }

            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".in.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".oracle.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".out.responses.json")))
                .IsEqualTo(oracleStatus == 200)
                .Because(caseName);
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".meta.json"))).IsTrue();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task S7UpstreamFixtureMatchesOracleDeltasMetadataHeadersAndEffects(CancellationToken ct)
    {
        string directory = Path.Combine(ResponsesOracleProvenanceTests.FindRepoRoot(), "bench", "scenarios", "s7");
        byte[] requestBody = await File.ReadAllBytesAsync(Path.Combine(directory, "request.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(
            Path.Combine(directory, "upstream.responses.meta.json"));
        JsonElement metaRoot = meta.RootElement;
        bool applyPatch = metaRoot.GetProperty("applyPatch").GetBoolean();

        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            requestBody,
            "application/json",
            applyPatch);
        await Assert.That(validation.Error).IsNull();
        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await CreateResolverAsync(metaRoot, ct);
        ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Responses);
        var profile = new ModelProfile(resolution.Model);
        Dictionary<string, string> inbound = ReadHeaders(metaRoot.GetProperty("inboundHeaders"));
        CopilotRequestContext context = CopilotRequestContext.Read(BuildHeaderDictionary(inbound));
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(facts, resolution, profile, context);

        using var buffer = new JsonRewriteBuffer(Math.Max(256, requestBody.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            requestBody,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            buffer);
        string actual = Encoding.UTF8.GetString(rewritten.Body.Span);
        string expected = await File.ReadAllTextAsync(Path.Combine(directory, "upstream.responses.json"), ct);
        await Assert.That(FixtureJson.CanonicalEqual(actual, expected))
            .IsTrue()
            .Because($"actual {actual} expected {expected}");

        Dictionary<string, string> actualHeaders = new(plan.Headers, StringComparer.Ordinal);
        var expectedHeaders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in metaRoot.GetProperty("expectedHeaders").EnumerateObject())
        {
            expectedHeaders[property.Name] = property.Value.GetString()!;
        }

        await Assert.That(actualHeaders.Count).IsEqualTo(expectedHeaders.Count);
        foreach ((string name, string value) in expectedHeaders)
        {
            await Assert.That(actualHeaders.TryGetValue(name, out string? actualValue)).IsTrue().Because(name);
            await Assert.That(actualValue).IsEqualTo(value).Because(name);
        }

        List<string> expectedEffects = metaRoot.GetProperty("expectedEffects").EnumerateArray()
            .Select(static item => item.GetString()!)
            .Order(StringComparer.Ordinal)
            .ToList();
        List<string> actualEffects = plan.Effects.Order(StringComparer.Ordinal).ToList();
        await Assert.That(string.Join("\n", actualEffects)).IsEqualTo(string.Join("\n", expectedEffects));

        JsonElement oracle = JsonElement.Parse(
            await File.ReadAllTextAsync(Path.Combine(directory, "upstream.responses.oracle.json"), ct));
        foreach (JsonElement delta in metaRoot.GetProperty("deltas").EnumerateArray())
        {
            string id = delta.GetProperty("id").GetString()!;
            await Assert.That(AllowedDeltaIds.Contains(id)).IsTrue().Because(id);
        }

        JsonElement patchedOracle = FixtureJson.ApplyDeltaPatches(
            oracle,
            metaRoot.GetProperty("deltas"));
        await Assert.That(FixtureJson.CanonicalEqual(patchedOracle, JsonElement.Parse(expected)))
            .IsTrue()
            .Because("patched oracle must equal upstream.responses.json");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamingPathMatchesDomPathForEveryFixture(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotResponsesWire");
        int cases = 0;
        foreach (string caseName in CaseNames())
        {
            byte[] requestBody = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            if (meta.RootElement.GetProperty("oracleStatus").GetInt32() != 200)
            {
                continue;
            }

            bool applyPatch = meta.RootElement.GetProperty("applyPatch").GetBoolean();
            OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
                requestBody,
                "application/json",
                applyPatch);
            OpenAiResponsesRequestFacts facts = validation.Facts!;
            ModelResolver resolver = await CreateResolverAsync(meta.RootElement, ct);
            ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Responses);
            var profile = new ModelProfile(resolution.Model);
            CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(
                facts,
                resolution,
                profile,
                new CopilotRequestContext());

            using var buffer = new JsonRewriteBuffer(Math.Max(256, requestBody.Length + 64));
            JsonRewriteResult streaming = JsonStreamRewriter.RewriteInto(
                requestBody,
                plan.RequestOps,
                facts.GenericFacts,
                headers: null,
                buffer);
            JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(
                facts.Root,
                requestBody,
                facts.HadBom,
                plan.RequestOps,
                facts.GenericFacts);
            await Assert.That(streaming.BodyChanged).IsEqualTo(dom.BodyChanged).Because(caseName);
            await Assert.That(FixtureJson.CanonicalEqual(
                Encoding.UTF8.GetString(streaming.Body.Span),
                Encoding.UTF8.GetString(dom.Body.Span))).IsTrue()
                .Because($"{caseName}: streaming {Encoding.UTF8.GetString(streaming.Body.Span)} dom {Encoding.UTF8.GetString(dom.Body.Span)}");
            cases++;
        }

        await Assert.That(cases).IsGreaterThanOrEqualTo(40);
    }

    [Test, Timeout(10_000)]
    public async Task LegacyPromptRejectedAndConnectorRejected(CancellationToken ct)
    {
        byte[] prompt = Encoding.UTF8.GetBytes("""{"model":"gpt-4.1","input":"hi","prompt":{"id":"p1"}}""");
        OpenAiResponsesValidationResult promptValidation = OpenAiResponsesRequestValidator.Validate(prompt, "application/json", true);
        OpenAiResponsesRequestFacts promptFacts = promptValidation.Facts!;
        ModelResolver resolver = await CreateResolverFromJsonAsync("""{"data":[{"id":"gpt-4.1","supported_endpoints":["/responses"],"capabilities":{"supports":{},"limits":{}}}]}""", ct);
        ModelResolutionResult promptResolution = resolver.Resolve("gpt-4.1", ModelResolutionScope.Responses);
        ProxyErrorException? promptError = null;
        try
        {
            _ = CopilotResponsesPatchPlan.Build(
                promptFacts,
                promptResolution,
                new ModelProfile(promptResolution.Model),
                new CopilotRequestContext());
        }
        catch (ProxyErrorException ex)
        {
            promptError = ex;
        }

        await Assert.That(promptError).IsNotNull();
        await Assert.That(promptError!.Error.HttpStatus).IsEqualTo(400);
        await Assert.That(promptError.Error.Param).IsEqualTo("prompt");

        byte[] connector = Encoding.UTF8.GetBytes(
            """{"model":"gpt-4.1","input":"hi","tools":[{"type":"mcp","server_label":"m","connector_id":"c"}]}""");
        OpenAiResponsesRequestFacts connectorFacts = OpenAiResponsesRequestValidator.Validate(connector, "application/json", true).Facts!;
        ProxyErrorException? connectorError = null;
        try
        {
            _ = CopilotResponsesPatchPlan.Build(
                connectorFacts,
                promptResolution,
                new ModelProfile(promptResolution.Model),
                new CopilotRequestContext());
        }
        catch (ProxyErrorException ex)
        {
            connectorError = ex;
        }

        await Assert.That(connectorError).IsNotNull();
        await Assert.That(connectorError!.Error.HttpStatus).IsEqualTo(400);
        await Assert.That(connectorError.Error.Param).IsEqualTo("tools[0].connector_id");

        byte[] promptNull = Encoding.UTF8.GetBytes("""{"model":"gpt-4.1","input":"hi","prompt":null}""");
        OpenAiResponsesRequestFacts nullFacts = OpenAiResponsesRequestValidator.Validate(promptNull, "application/json", true).Facts!;
        CopilotResponsesPatchPlan nullPlan = CopilotResponsesPatchPlan.Build(
            nullFacts,
            promptResolution,
            new ModelProfile(promptResolution.Model),
            new CopilotRequestContext());
        JsonRewriteResult rewritten = JsonStreamRewriter.Rewrite(promptNull, nullPlan.RequestOps, nullFacts.GenericFacts);
        await Assert.That(ContainsProperty(JsonElement.Parse(Encoding.UTF8.GetString(rewritten.Body.Span)), "prompt")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LegacyDeltasArePresentInFixtures(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotResponsesWire");
        int legacy = 0;
        int scoped = 0;
        foreach (string caseName in CaseNames())
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            List<string> ids = meta.RootElement.GetProperty("deltas").EnumerateArray()
                .Select(static delta => delta.GetProperty("id").GetString()!)
                .ToList();
            if (ids.Contains("legacy-upgrade")) legacy++;
            if (ids.Contains("deprecated-dropped")) legacy++;
            if (ids.Contains("responses-schema-annotation-scope")) scoped++;
        }

        await Assert.That(legacy).IsGreaterThanOrEqualTo(4);
        await Assert.That(scoped).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RequestOpOrderPutsLegacyMarkerModelToolsStoreFilterPhaseFilterFloorStreamEffort(CancellationToken ct)
    {
        const string body = """
            {"model":"reasoner-a","input":[{"type":"message","role":"user","content":"__SUBAGENT_MARKER__{\"agent_id\":\"a\"}"}],"tools":[{"type":"custom","name":"apply_patch"}],"store":true,"temperature":1,"max_output_tokens":1,"stream":null,"reasoning":{"effort":"max","generate_summary":"auto"}}
            """;
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        OpenAiResponsesRequestFacts facts = OpenAiResponsesRequestValidator.Validate(bytes, "application/json", true).Facts!;
        ModelResolver resolver = await CreateResolverFromJsonAsync("""{"data":[{"id":"reasoner-a","supported_endpoints":["/responses"],"capabilities":{"supports":{"reasoning_effort":["low","medium","high"]},"limits":{}}}]}""", ct);
        ModelResolutionResult resolution = resolver.Resolve("reasoner-a", ModelResolutionScope.Responses);
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(
            facts,
            resolution,
            new ModelProfile(resolution.Model),
            new CopilotRequestContext());
        List<JsonRewriteOpKind> kinds = plan.RequestOps.Select(static op => op.Kind).ToList();
        await Assert.That(kinds.IndexOf(JsonRewriteOpKind.RenameKey)).IsLessThan(kinds.IndexOf(JsonRewriteOpKind.RewriteString));
        await Assert.That(kinds.IndexOf(JsonRewriteOpKind.ReplaceSubtree)).IsLessThan(kinds.IndexOf(JsonRewriteOpKind.ClampNumber));
        await Assert.That(kinds.IndexOf(JsonRewriteOpKind.RemoveArrayElementsWhere)).IsLessThan(kinds.IndexOf(JsonRewriteOpKind.ClampNumber));
        await Assert.That(kinds.LastIndexOf(JsonRewriteOpKind.SetAtPath)).IsGreaterThan(kinds.IndexOf(JsonRewriteOpKind.ClampNumber));
    }

    private static Dictionary<string, string> ReadHeaders(JsonElement headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in headers.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String)
            {
                result[property.Name] = property.Value.GetString()!;
            }
        }

        return result;
    }

    private static HeaderDictionary BuildHeaderDictionary(Dictionary<string, string> headers)
    {
        var dictionary = new HeaderDictionary();
        foreach ((string name, string value) in headers)
        {
            dictionary[name] = value;
        }

        return dictionary;
    }

    private static async Task<ModelResolver> CreateResolverAsync(JsonElement meta, CancellationToken ct)
    {
        JsonElement catalog = meta.GetProperty("catalog");
        string modelsJson = "{\"data\":" + catalog.GetRawText() + "}";
        return await CreateResolverFromJsonAsync(modelsJson, ct);
    }

    private static async Task<ModelResolver> CreateResolverFromJsonAsync(string modelsJson, CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(modelsJson, Encoding.UTF8, "application/json"),
        });
        var catalogModel = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await catalogModel.InitializeAsync(ct);
        return new ModelResolver(catalogModel);
    }

    private static bool ContainsProperty(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out _);
}
