using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class CopilotChatWireRequestTests
{
    private static readonly HashSet<string> AllowedDeltaIds =
    [
        "chat-token-field",
        "legacy-upgrade",
        "chat-validation-current-fields",
        "chat-duplicate-keys",
        "chat-invalid-utf8",
        "chat-content-type",
        "chat-response-no-choices",
    ];

    public static IEnumerable<string> CaseNames()
    {
        string directory = FixtureJson.FixtureDirectory("CopilotChatWire");
        foreach (string path in Directory.GetFiles(directory, "*.in.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".in.json".Length];
        }
    }

    public static IEnumerable<string> PassthroughCases() => CaseNames().Except(ChatRequestShapingTests.ChatCases());

    [Test, MethodDataSource(nameof(PassthroughCases)), Timeout(10_000)]
    public Task RequestFixtureMatchesOracle(string caseName, CancellationToken ct) => AssertRequestFixtureAsync(caseName, ct);

    internal static async Task AssertRequestFixtureAsync(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotChatWire");
        byte[] requestBody = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));

        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(requestBody, "application/json");
        await Assert.That(validation.Error is null).IsTrue();

        OpenAiChatRequestFacts facts = validation.Facts!;
        ModelResolver resolver = await CreateResolverAsync(meta.RootElement, ct);
        ModelResolutionResult resolution = resolver.Resolve(facts.Model);
        CopilotRequestContext context = CopilotRequestContext.Read(ReadHeaders(meta.RootElement.GetProperty("inboundHeaders")));

        CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(facts, resolution, context);
        using var buffer = new JsonRewriteBuffer(Math.Max(256, requestBody.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(requestBody, plan.RequestOps, facts.GenericFacts, headers: null, buffer);
        if (rewritten.BodyChanged)
        {
            await Assert.That(rewritten.Body.Span.SequenceEqual(buffer.WrittenMemory.Span)).IsTrue()
                .Because($"{caseName}: RewriteInto must write the rewritten body into the supplied buffer");
        }

        string actual = Encoding.UTF8.GetString(rewritten.Body.Span);
        string expectedPath = Path.Combine(directory, caseName + ".out.chat.json");
        string expected = await File.ReadAllTextAsync(expectedPath, ct);
        await Assert.That(FixtureJson.CanonicalEqual(actual, expected))
            .IsTrue()
            .Because($"{caseName}: actual {actual} expected {expected}");

        Dictionary<string, string> actualHeaders = NormalizeHeaders(plan.Headers, meta.RootElement);
        var expectedHeaders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in meta.RootElement.GetProperty("expectedHeaders").EnumerateObject())
        {
            expectedHeaders[property.Name] = property.Value.GetString()!;
        }

        await Assert.That(actualHeaders.Count).IsEqualTo(expectedHeaders.Count);
        foreach ((string name, string value) in expectedHeaders)
        {
            await Assert.That(actualHeaders.TryGetValue(name, out string? actualValue)).IsTrue();
            await Assert.That(actualValue).IsEqualTo(value);
        }

        var expectedEffects = meta.RootElement.GetProperty("expectedEffects").EnumerateArray().Select(static item => item.GetString()!).Order(StringComparer.Ordinal).ToList();
        var actualEffects = plan.Effects.Order(StringComparer.Ordinal).ToList();
        await Assert.That(string.Join("\n", actualEffects)).IsEqualTo(string.Join("\n", expectedEffects));

        await AssertIntegrity(caseName, directory, meta.RootElement, expected);
    }

    [Test, Timeout(10_000)]
    public async Task FixtureSetIsCompleteAndUsesAllowedDeltas(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotChatWire");
        List<string> cases = CaseNames().ToList();
        await Assert.That(cases.Count).IsGreaterThanOrEqualTo(60);
        foreach (string caseName in cases)
        {
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            await AssertDeltaIds(caseName, meta.RootElement);
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".oracle.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".out.chat.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(directory, caseName + ".meta.json"))).IsTrue();
        }

        string scenarios = Path.Combine(FixtureJson.FixtureDirectory(), "..", "..", "..", "..", "..", "bench", "scenarios", "s1");
        if (!Directory.Exists(scenarios))
        {
            scenarios = Path.Combine(FindRepoRoot(), "bench", "scenarios", "s1");
        }

        using JsonDocument s1Meta = FixtureJson.ReadDocument(Path.Combine(scenarios, "upstream.chat.meta.json"));
        await AssertDeltaIds("s1", s1Meta.RootElement);
        using JsonDocument s1Oracle = FixtureJson.ReadDocument(Path.Combine(scenarios, "upstream.chat.oracle.json"));
        using JsonDocument s1Expected = FixtureJson.ReadDocument(Path.Combine(scenarios, "upstream.chat.json"));
        await Assert.That(FixtureJson.CanonicalEqual(
            FixtureJson.ApplyDeltaPatches(s1Oracle.RootElement, s1Meta.RootElement.GetProperty("deltas")),
            s1Expected.RootElement)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task StreamingPathMatchesDomPathForEveryFixture(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotChatWire");
        int cases = 0;
        foreach (string caseName in CaseNames())
        {
            byte[] requestBody = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
            using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
            OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(requestBody, "application/json");
            await Assert.That(validation.Error is null).IsTrue();
            OpenAiChatRequestFacts facts = validation.Facts!;
            ModelResolver resolver = await CreateResolverAsync(meta.RootElement, ct);
            ModelResolutionResult resolution = resolver.Resolve(facts.Model);
            CopilotRequestContext context = CopilotRequestContext.Read(ReadHeaders(meta.RootElement.GetProperty("inboundHeaders")));
            CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(facts, resolution, context);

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

        foreach (string json in GeneratedRemovalCorpus())
        {
            byte[] requestBody = Encoding.UTF8.GetBytes(json);
            OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(requestBody, "application/json");
            await Assert.That(validation.Error is null).IsTrue().Because($"{json}: {validation.Error?.Message}");
            OpenAiChatRequestFacts facts = validation.Facts!;
            CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(
                facts,
                new ModelResolutionResult(facts.Model, facts.Model, null),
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
            await Assert.That(streaming.BodyChanged).IsEqualTo(dom.BodyChanged).Because(json);
            await Assert.That(streaming.Body.Span.SequenceEqual(dom.Body.Span)).IsTrue()
                .Because($"{json}: streaming {Encoding.UTF8.GetString(streaming.Body.Span)} dom {Encoding.UTF8.GetString(dom.Body.Span)}");
            cases++;
        }

        await Assert.That(cases).IsGreaterThanOrEqualTo(250);
    }

    private static IEnumerable<string> GeneratedRemovalCorpus()
    {
        string[] removable =
        [
            "{\"role\":\"user\",\"content\":null}",
            "{\"role\":\"user\",\"content\":[]}",
            "{\"role\":\"user\",\"content\":\"\"}",
            "{\"role\":\"system\",\"content\":\"\"}",
            "{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"\"}]}",
            "{\"role\":\"user\",\"content\":\"<system-reminder>\\n__SUBAGENT_MARKER__{\\\"session_id\\\":\\\"s1\\\",\\\"agent_id\\\":\\\"a1\\\"}\\n</system-reminder>\"}",
        ];
        uint state = 0x5EED0005u;
        int Next(int bound)
        {
            state = (state * 1664525u) + 1013904223u;
            return (int)((state >> 8) % (uint)bound);
        }

        for (int index = 0; index < 200; index++)
        {
            var messages = new List<string>();
            int removals = 1 + Next(3);
            for (int i = 0; i < removals; i++)
            {
                messages.Add(removable[Next(removable.Length)]);
            }

            switch (index % 4)
            {
                case 0:
                    messages.Add("{\"role\":\"user\",\"content\":\"q\"}");
                    messages.Add("{\"role\":\"assistant\",\"content\":null,\"function_call\":{\"name\":\"f\",\"arguments\":\"{}\"}}");
                    messages.Add("{\"role\":\"function\",\"name\":\"f\",\"content\":\"r\"}");
                    messages.Add("{\"role\":\"user\",\"content\":\"next\"}");
                    yield return "{\"model\":\"m\",\"functions\":[{\"name\":\"f\",\"parameters\":{}}],\"messages\":["
                        + string.Join(",", messages) + "]}";
                    break;
                case 1:
                    messages.Add("{\"role\":\"assistant\",\"content\":" + (Next(2) == 0 ? "null" : "\"a\"") + "}");
                    messages.Add("{\"role\":\"user\",\"content\":\"u\",\"tool_call_id\":\"t" + Next(5) + "\"}");
                    if (Next(2) == 0)
                    {
                        messages.Add("{\"role\":\"assistant\",\"content\":\"z\"}");
                    }

                    yield return "{\"model\":\"m\",\"messages\":[" + string.Join(",", messages) + "]}";
                    break;
                case 2:
                    messages.Add("{\"role\":\"user\",\"content\":\"x\"}");
                    messages.Add("{\"role\":\"system\",\"content\":\"s\"}");
                    if (Next(2) == 0)
                    {
                        messages.Add("{\"role\":\"developer\",\"content\":\"d\"}");
                    }

                    if (Next(2) == 0)
                    {
                        messages.Add("{\"role\":\"assistant\",\"content\":\"y\"}");
                    }

                    yield return "{\"model\":\"m\",\"messages\":[" + string.Join(",", messages) + "]}";
                    break;
                default:
                    string callId = "c" + Next(4);
                    messages.Add("{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"a\"},{\"type\":\"text\",\"text\":\"\"}]}");
                    messages.Add("{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"id\":\"" + callId + "\",\"type\":\"function\",\"function\":{\"name\":\"g\",\"arguments\":\"{}\"}}]}");
                    messages.Add("{\"role\":\"tool\",\"tool_call_id\":\"" + callId + "\",\"content\":\"ok\"}");
                    yield return "{\"model\":\"m\",\"messages\":[" + string.Join(",", messages) + "]}";
                    break;
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task S1RequestPathAllocatesUnderFourKilobytes(CancellationToken ct)
    {
        string path = Path.Combine(FindRepoRoot(), "bench", "scenarios", "s1", "request.json");
        byte[] requestBody = await File.ReadAllBytesAsync(path, ct);
        CopilotRequestContext context = CopilotRequestContext.Read(new HeaderDictionary());
        int sink = 0;

        void Run()
        {
            OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(requestBody, "application/json");
            OpenAiChatRequestFacts facts = validation.Facts!;
            var resolution = new ModelResolutionResult(facts.Model, facts.Model, null);
            CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(facts, resolution, context);
            using var buffer = new JsonRewriteBuffer(Math.Max(256, requestBody.Length + 64));
            JsonRewriteResult result = JsonStreamRewriter.RewriteInto(
                requestBody,
                plan.RequestOps,
                facts.GenericFacts,
                headers: null,
                buffer);
            sink += result.Body.Length;
        }

        for (int iteration = 0; iteration < 256; iteration++)
        {
            Run();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 256; iteration++)
        {
            Run();
        }

        long bytesPerRequest = (GC.GetAllocatedBytesForCurrentThread() - before) / 256;
        await Assert.That(bytesPerRequest).IsLessThanOrEqualTo(4096)
            .Because($"S1 request path allocated {bytesPerRequest} B/request");
        await Assert.That(sink).IsGreaterThan(0);
    }

    private static async Task AssertIntegrity(string caseName, string directory, JsonElement meta, string expectedText)
    {
        await AssertDeltaIds(caseName, meta);
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".oracle.json"));
        using JsonDocument expected = JsonDocument.Parse(expectedText);
        JsonElement patched = FixtureJson.ApplyDeltaPatches(oracle.RootElement, meta.GetProperty("deltas"));
        await Assert.That(FixtureJson.CanonicalEqual(patched, expected.RootElement))
            .IsTrue()
            .Because($"{caseName}: oracle patch result {FixtureJson.CanonicalText(patched)} expected {expectedText}");
    }

    private static async Task AssertDeltaIds(string caseName, JsonElement meta)
    {
        foreach (JsonElement delta in meta.GetProperty("deltas").EnumerateArray())
        {
            string id = delta.GetProperty("id").GetString()!;
            await Assert.That(AllowedDeltaIds.Contains(id)).IsTrue().Because($"{caseName}: unknown delta id {id}");
            await Assert.That(delta.GetProperty("patch").ValueKind).IsEqualTo(JsonValueKind.Array);
        }
    }

    private static HeaderDictionary ReadHeaders(JsonElement headers)
    {
        var dictionary = new HeaderDictionary();
        foreach (JsonProperty property in headers.EnumerateObject())
        {
            dictionary[property.Name] = property.Value.GetString()!;
        }

        return dictionary;
    }

    private static Dictionary<string, string> NormalizeHeaders(IReadOnlyDictionary<string, string> headers, JsonElement meta)
    {
        bool hasClientInteractionId = meta.GetProperty("inboundHeaders").EnumerateObject()
            .Any(static property => string.Equals(property.Name, "x-interaction-id", StringComparison.OrdinalIgnoreCase));
        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string value) in headers)
        {
            if (!hasClientInteractionId && name == "X-Interaction-Id" && Guid.TryParse(value, out _))
            {
                normalized[name] = "<uuid>";
            }
            else
            {
                normalized[name] = value;
            }
        }

        return normalized;
    }

    private static async Task<ModelResolver> CreateResolverAsync(JsonElement meta, CancellationToken ct)
    {
        JsonElement catalog = meta.GetProperty("catalog");
        string modelsJson = "{\"data\":[]}";
        if (catalog.ValueKind == JsonValueKind.Object)
        {
            string id = catalog.GetProperty("id").GetString()!;
            string capabilities = catalog.TryGetProperty("capabilities", out JsonElement capabilitiesElement)
                ? ",\"capabilities\":" + capabilitiesElement.GetRawText()
                : string.Empty;
            modelsJson = $"{{\"data\":[{{\"id\":\"{id}\",\"vendor\":\"test\",\"name\":\"test\",\"supported_endpoints\":[\"/chat/completions\"]{capabilities}}}]}}";
        }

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

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
