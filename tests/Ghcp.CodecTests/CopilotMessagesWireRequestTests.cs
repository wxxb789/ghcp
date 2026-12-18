using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class CopilotMessagesWireRequestTests
{
    private static readonly HashSet<string> AllowedDeltaIds =
    [
        "legacy-upgrade",
        "messages-duplicate-keys",
        "messages-invalid-utf8",
        "messages-content-type",
        "messages-non-native-pending",
        "messages-response-bytes",
        "messages-sse-multiline",
        "messages-family-native",
        "diagnostic-headers",
        "queue-pending",
        "runtime-error-message",
        "chat-response-no-choices",
    ];

    public static IEnumerable<string> CaseNames()
    {
        string directory = FixtureJson.FixtureDirectory("CopilotMessagesWire");
        foreach (string path in Directory.GetFiles(directory, "*.in.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".in.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestFixtureMatchesOracle(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotMessagesWire");
        byte[] requestBody = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        bool acceptToolReference = meta.RootElement.GetProperty("acceptToolReference").GetBoolean();
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            requestBody,
            "application/json",
            acceptToolReference);
        await Assert.That(validation.Error).IsNull().Because(caseName);

        AnthropicMessagesRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await CreateResolverAsync(meta.RootElement, ct);
        ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Messages);
        var profile = new ModelProfile(resolution.Model);
        Dictionary<string, string> inbound = ReadHeaders(meta.RootElement.GetProperty("inboundHeaders"));
        CopilotRequestContext context = CopilotRequestContext.Read(BuildHeaderDictionary(inbound));
        inbound.TryGetValue("anthropic-beta", out string? betaHeader);
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(facts, resolution, profile, context, betaHeader);

        using var buffer = new JsonRewriteBuffer(Math.Max(256, requestBody.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            requestBody,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            buffer);
        string actual = Encoding.UTF8.GetString(rewritten.Body.Span);
        string expected = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".out.messages.json"), ct);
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
    public async Task FixtureSetIsCompleteAndUsesAllowedDeltas(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotMessagesWire");
        List<string> cases = CaseNames().ToList();
        await Assert.That(cases.Count).IsGreaterThanOrEqualTo(45);
        foreach (string caseName in cases)
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            foreach (JsonElement delta in meta.RootElement.GetProperty("deltas").EnumerateArray())
            {
                string id = delta.GetProperty("id").GetString()!;
                await Assert.That(AllowedDeltaIds.Contains(id)).IsTrue().Because($"{caseName}: {id}");
            }

            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".oracle.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".out.messages.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".meta.json"))).IsTrue();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoExpectedMessagesFixtureCarriesOutputFormat(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotMessagesWire");
        string scenarios = Path.Combine(FindRepoRoot(), "bench", "scenarios");
        IEnumerable<string> files = Directory.GetFiles(directory, "*.out.messages.json")
            .Concat(Directory.GetFiles(scenarios, "upstream.messages.json", SearchOption.AllDirectories));
        int scanned = 0;
        foreach (string file in files.Order(StringComparer.Ordinal))
        {
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(file, ct));
            await Assert.That(ContainsProperty(document.RootElement, "output_format")).IsFalse().Because(file);
            scanned++;
        }

        await Assert.That(scanned).IsGreaterThanOrEqualTo(72);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamingPathMatchesDomPathForEveryFixture(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotMessagesWire");
        int cases = 0;
        foreach (string caseName in CaseNames())
        {
            byte[] requestBody = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            bool acceptToolReference = meta.RootElement.GetProperty("acceptToolReference").GetBoolean();
            AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
                requestBody,
                "application/json",
                acceptToolReference);
            await Assert.That(validation.Error).IsNull().Because(caseName);
            AnthropicMessagesRequestFacts facts = validation.Facts!;
            ModelResolver resolver = await CreateResolverAsync(meta.RootElement, ct);
            ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Messages);
            var profile = new ModelProfile(resolution.Model);
            Dictionary<string, string> inbound = ReadHeaders(meta.RootElement.GetProperty("inboundHeaders"));
            CopilotRequestContext context = CopilotRequestContext.Read(BuildHeaderDictionary(inbound));
            inbound.TryGetValue("anthropic-beta", out string? betaHeader);
            CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(facts, resolution, profile, context, betaHeader);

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
            await Assert.That(streaming.Body.Span.SequenceEqual(dom.Body.Span)).IsTrue()
                .Because($"{caseName}: streaming {Encoding.UTF8.GetString(streaming.Body.Span)} dom {Encoding.UTF8.GetString(dom.Body.Span)}");
            cases++;
        }

        await Assert.That(cases).IsGreaterThanOrEqualTo(45);
    }

    [Test, Timeout(10_000)]
    public async Task LegacyUpgradeFixtureIdsAreListed(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotMessagesWire");
        List<string> legacyCases = CaseNames().Where(static name => name.StartsWith("legacy-", StringComparison.Ordinal)).ToList();
        await Assert.That(legacyCases.Count).IsGreaterThanOrEqualTo(5);
        foreach (string caseName in legacyCases)
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            bool hasLegacyDelta = meta.RootElement.GetProperty("deltas").EnumerateArray()
                .Any(static delta => delta.GetProperty("id").GetString() == "legacy-upgrade");
            await Assert.That(hasLegacyDelta).IsTrue().Because(caseName);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RequestOpsAreInCanonicalOrder(CancellationToken ct)
    {
        const string body = """
            {"model":"claude-opus-5-5","max_tokens":40000,"temperature":0.2,"top_p":0.8,"citations":[],"output_format":{"type":"json_schema","schema":{}},"messages":[{"role":"user","content":"hi"}]}
            """;
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body),
            "application/json");
        AnthropicMessagesRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await CreateResolverAsyncFromJsonAsync("""{"data":[{"id":"claude-opus-5.5","supported_endpoints":["/v1/messages"],"capabilities":{"supports":{"reasoning_effort":["low","medium","high"]},"limits":{"max_output_tokens":32000}}}]}""", ct);
        ModelResolutionResult resolution = resolver.Resolve(facts.Model, ModelResolutionScope.Messages);
        var profile = new ModelProfile(resolution.Model);
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(
            facts,
            resolution,
            profile,
            new CopilotRequestContext(),
            anthropicBetaHeader: null);

        List<JsonRewriteOpKind> kinds = plan.RequestOps.Select(static op => op.Kind).ToList();
        await Assert.That(kinds.IndexOf(JsonRewriteOpKind.RenameKey)).IsLessThan(kinds.IndexOf(JsonRewriteOpKind.SetAtPath));
        await Assert.That(kinds.IndexOf(JsonRewriteOpKind.RewriteString)).IsLessThan(kinds.IndexOf(JsonRewriteOpKind.RemoveArrayElementsWhere));
        await Assert.That(kinds.IndexOf(JsonRewriteOpKind.ProjectObject)).IsLessThan(kinds.IndexOf(JsonRewriteOpKind.ClampNumber));
        await Assert.That(kinds.IndexOf(JsonRewriteOpKind.ClampNumber)).IsLessThan(kinds.LastIndexOf(JsonRewriteOpKind.ReplaceSubtree));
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
        string modelsJson = catalog.ValueKind == JsonValueKind.Array
            ? "{\"data\":" + catalog.GetRawText() + "}"
            : "{\"data\":[]}";
        return await CreateResolverAsyncFromJsonAsync(modelsJson, ct);
    }

    private static async Task<ModelResolver> CreateResolverAsyncFromJsonAsync(string modelsJson, CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(modelsJson, Encoding.UTF8, "application/json"),
        });
        var catalogModel = new ModelCatalog(new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion), new CatalogBearerSource());
        await catalogModel.InitializeAsync(ct);
        return new ModelResolver(catalogModel);
    }

    private static bool ContainsProperty(JsonElement element, string name) =>
        element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Any(property =>
                property.Name == name || ContainsProperty(property.Value, name)),
            JsonValueKind.Array => element.EnumerateArray().Any(item => ContainsProperty(item, name)),
            _ => false,
        };

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
