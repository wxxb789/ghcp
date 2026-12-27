using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.CodecTests;

public sealed class ClaudeFamilyResolutionTests
{
    private static string OraclePath => Path.Combine(FixtureJson.FixtureDirectory("ModelResolution"), "claude-family.oracle.json");

    public static IEnumerable<int> RowIndices()
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        int count = document.RootElement.GetProperty("rows").GetArrayLength();
        for (int index = 0; index < count; index++)
        {
            yield return index;
        }
    }

    [Test, MethodDataSource(nameof(RowIndices)), Timeout(10_000)]
    public async Task OracleRowResolvesAsGhcProxy(int rowIndex, CancellationToken ct)
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        JsonElement row = document.RootElement.GetProperty("rows")[rowIndex];
        string catalogName = row.GetProperty("catalog").GetString()!;
        string id = row.GetProperty("id").GetString()!;
        string expectedResolved = row.GetProperty("resolved").GetString()!;
        ModelResolver resolver = await CreateResolverAsync(document.RootElement, catalogName, row.GetProperty("env"), ct);
        ModelResolutionResult result = resolver.Resolve(id, ModelResolutionScope.Messages);

        await Assert.That(result.RequestedModel).IsEqualTo(id);
        await Assert.That(result.ResolvedModel).IsEqualTo(expectedResolved)
            .Because($"{catalogName} {id} -> {result.ResolvedModel} expected {expectedResolved}");
        await Assert.That(result.Changed).IsEqualTo(!string.Equals(id, expectedResolved, StringComparison.Ordinal));

        JsonElement catalog = document.RootElement.GetProperty("catalogs").GetProperty(catalogName);
        bool exists = catalog.EnumerateArray().Any(model => model.GetProperty("id").GetString() == expectedResolved);
        await Assert.That(result.Model is not null).IsEqualTo(exists).Because($"{catalogName} {id} {expectedResolved}");
        if (result.Model is not null)
        {
            await Assert.That(result.Model.Id.GetString()).IsEqualTo(expectedResolved);
        }

        ModelResolutionReason expectedReason = expectedResolved == id
            ? ModelResolutionReason.Exact
            : catalog.EnumerateArray().Any(model =>
                    string.Equals(
                        model.GetProperty("id").GetString()!.Replace('.', '-'),
                        id.Replace('.', '-'),
                        StringComparison.Ordinal))
                ? ModelResolutionReason.Normalized
                : ModelResolutionReason.Family;
        await Assert.That(result.Reason).IsEqualTo(expectedReason).Because($"{catalogName} {id} {expectedReason}");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ChatScopeMapsFamily(CancellationToken ct)
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        ModelResolver resolver = await CreateResolverAsync(document.RootElement, "A", default, ct);
        ModelResolutionResult result = resolver.Resolve("claude-opus-4-1-20250805", ModelResolutionScope.Chat);
        await Assert.That(result.RequestedModel).IsEqualTo("claude-opus-4-1-20250805");
        await Assert.That(result.ResolvedModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Changed).IsTrue();
        await Assert.That(result.Reason).IsEqualTo(ModelResolutionReason.Family);
        await Assert.That(result.Model).IsNotNull();
        await Assert.That(result.Model!.Id.GetString()).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Steps.Count).IsEqualTo(1);
        await Assert.That(result.Steps[0].TagText).IsEqualTo("MODEL_RESOLVE");
        await Assert.That(result.Steps[0].From).IsEqualTo("claude-opus-4-1-20250805");
        await Assert.That(result.Steps[0].To).IsEqualTo("claude-opus-5.5");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FixtureHasEveryCatalogRowPlusEnvAndAbsentDefault(CancellationToken ct)
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        JsonElement rows = document.RootElement.GetProperty("rows");
        await Assert.That(rows.GetArrayLength()).IsGreaterThanOrEqualTo(36);
        int catalogARows = 0;
        int catalogBRows = 0;
        bool envCase = false;
        bool absentDefaultCase = false;
        foreach (JsonElement row in rows.EnumerateArray())
        {
            string catalogName = row.GetProperty("catalog").GetString()!;
            if (catalogName == "A")
            {
                catalogARows++;
            }
            else if (catalogName == "B")
            {
                catalogBRows++;
            }

            JsonElement env = row.GetProperty("env");
            envCase |= env.ValueKind == JsonValueKind.Object && env.TryGetProperty("MODEL_FALLBACK_CLAUDE_HAIKU", out _);
            absentDefaultCase |= catalogName == "C" && row.GetProperty("ghcProxyPath").GetString() == "/chat/completions";
        }

        await Assert.That(catalogARows).IsGreaterThanOrEqualTo(17);
        await Assert.That(catalogBRows).IsGreaterThanOrEqualTo(17);
        await Assert.That(envCase).IsTrue();
        await Assert.That(absentDefaultCase).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    internal static Task<ModelResolver> CreateResolverAsync(
        JsonElement fixtureRoot,
        string catalogName,
        JsonElement env,
        CancellationToken ct) =>
        CreateResolverAsync(fixtureRoot.GetProperty("catalogs").GetProperty(catalogName), env, ct);

    internal static async Task<ModelResolver> CreateResolverAsync(JsonElement catalog, JsonElement env, CancellationToken ct)
    {
        string modelsJson = "{\"data\":" + catalog.GetRawText() + "}";
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(modelsJson, Encoding.UTF8, "application/json"),
        });
        var modelCatalog = new ModelCatalog(new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion), new CatalogBearerSource());
        await modelCatalog.InitializeAsync(ct);
        ModelFallbackSelection selection = ModelFallbackSelection.CreateDefault();
        if (env.ValueKind == JsonValueKind.Object && env.TryGetProperty("MODEL_FALLBACK_CLAUDE_HAIKU", out JsonElement haiku))
        {
            selection = new ModelFallbackSelection
            {
                ClaudeOpus = selection.ClaudeOpus,
                ClaudeSonnet = selection.ClaudeSonnet,
                ClaudeHaiku = new Sourced<string?>(haiku.GetString(), GhcpOptionSource.Environment),
            };
        }

        return new ModelResolver(CodecRuntimeFixture.Accessor(modelCatalog), selection);
    }
}
