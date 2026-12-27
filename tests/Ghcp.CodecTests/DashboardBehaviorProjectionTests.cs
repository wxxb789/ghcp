using System.Text.Json;
using Ghcp.Features.DashboardBehavior;
using Ghcp.Features.RequestActivity;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardBehaviorProjectionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    private static BehaviorResponse Build(
        string caseName,
        RequestActivityStore? store = null)
    {
        using JsonDocument fixture = ObservabilityEvidence.FixtureJsonAsync(
            ObservabilityEvidence.BehaviorFixtures + "/behavior-cases.json", CancellationToken.None).GetAwaiter().GetResult();
        JsonElement inputJson = fixture.RootElement.GetProperty(caseName).GetProperty("input");
        var live = new DashboardBehaviorLiveRouting(
            inputJson.GetProperty("autoCorrectEnabled").GetBoolean(),
            new DashboardBehaviorFamilyFallbacks(
                inputJson.GetProperty("familyFallbacks").GetProperty("claudeOpus").GetString()!,
                inputJson.GetProperty("familyFallbacks").GetProperty("claudeSonnet").GetString()!,
                inputJson.GetProperty("familyFallbacks").GetProperty("claudeHaiku").GetString()!));
        var overload = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in inputJson.GetProperty("overloadFallbacks").EnumerateObject())
        {
            overload[property.Name] = property.Value.GetString()!;
        }

        var input = new DashboardBehaviorInput
        {
            LiveModelRouting = () => live,
            OverloadFallbacks = overload,
            ResponsesChatCompletionsFallback = inputJson.GetProperty("responsesChatCompletionsFallback").GetBoolean(),
            FunctionApplyPatch = inputJson.GetProperty("functionApplyPatch").GetBoolean(),
        };
        var handler = new DashboardBehaviorHandler(store ?? new RequestActivityStore(new FakeTimeProvider(T0)), input, new FakeTimeProvider(T0));
        return handler.Build();
    }

    private static JsonDocument Serialize(BehaviorResponse response) =>
        JsonDocument.Parse(JsonSerializer.Serialize(response, DashboardBehaviorJsonContext.Default.BehaviorResponse));

    private static async Task<JsonElement> FixtureRootAsync()
    {
        JsonDocument fixture = await ObservabilityEvidence.FixtureJsonAsync(
            ObservabilityEvidence.BehaviorFixtures + "/behavior-cases.json", CancellationToken.None);
        return fixture.RootElement.Clone();
    }

    [Test]
    public async Task DefaultProjectionMatchesFixture(CancellationToken ct)
    {
        JsonElement root = await FixtureRootAsync();
        BehaviorResponse response = Build("defaults");
        using JsonDocument actual = Serialize(response);
        JsonElement expected = root.GetProperty("defaults").GetProperty("expected");
        foreach (string section in new[] { "modelRouting", "strategies", "parameterHandling", "contextManagement", "toolCompatibility" })
        {
            await Assert.That(JsonElement.DeepEquals(actual.RootElement.GetProperty(section), expected.GetProperty(section))).IsTrue()
                .Because(section + ": " + actual.RootElement.GetProperty(section).GetRawText());
        }
    }

    [Test]
    public async Task ConfiguredFallbacksFollowLiveDelegate(CancellationToken ct)
    {
        JsonElement root = await FixtureRootAsync();
        BehaviorResponse response = Build("configured");
        JsonElement expected = root.GetProperty("configured").GetProperty("expected");
        await Assert.That(response.ModelRouting.AutoCorrect.Enabled).IsEqualTo(expected.GetProperty("autoCorrect").GetProperty("enabled").GetBoolean());
        await Assert.That(response.ModelRouting.FamilyFallbacks.ClaudeOpus).IsEqualTo(expected.GetProperty("familyFallbacks").GetProperty("claudeOpus").GetString());
        await Assert.That(response.ModelRouting.FamilyFallbacks.ClaudeSonnet).IsEqualTo(expected.GetProperty("familyFallbacks").GetProperty("claudeSonnet").GetString());
        await Assert.That(response.ModelRouting.FamilyFallbacks.ClaudeHaiku).IsEqualTo(expected.GetProperty("familyFallbacks").GetProperty("claudeHaiku").GetString());
    }

    [Test]
    public async Task OverloadFallbacksAreSortedOrdinal(CancellationToken ct)
    {
        JsonElement root = await FixtureRootAsync();
        BehaviorResponse response = Build("configured");
        string[] expected = [.. root.GetProperty("configured").GetProperty("expected").GetProperty("overloadFallbacksOrder").EnumerateArray().Select(item => item.GetString()!)];
        await Assert.That(response.ModelRouting.OverloadFallbacks.Keys.SequenceEqual(expected)).IsTrue();
        await Assert.That(response.ModelRouting.OverloadFallbacks["a-model"]).IsEqualTo("fallback-a");
    }

    [Test]
    public async Task ToolCompatibilityTogglesFollowResolvedOptions(CancellationToken ct)
    {
        JsonElement root = await FixtureRootAsync();
        BehaviorResponse response = Build("configured");
        using JsonDocument actual = Serialize(response);
        await Assert.That(JsonElement.DeepEquals(
            actual.RootElement.GetProperty("toolCompatibility"),
            root.GetProperty("configured").GetProperty("expected").GetProperty("toolCompatibility"))).IsTrue();
    }

    [Test]
    public async Task EffectsIncludeCatalogueOrderThenLiveCountsAndSortedDynamic(CancellationToken ct)
    {
        JsonElement root = await FixtureRootAsync();
        JsonElement effectsCase = root.GetProperty("effectsCase");
        var time = new FakeTimeProvider(T0);
        var store = new RequestActivityStore(time);
        store.Start("req-effects", null, "POST", "/v1/messages");
        foreach (JsonProperty property in effectsCase.GetProperty("counts").EnumerateObject())
        {
            for (int index = 0; index < property.Value.GetInt32(); index++)
            {
                store.RecordEffect("req-effects", property.Name);
            }
        }

        BehaviorResponse response = Build("defaults", store);
        await Assert.That(response.Effects.Count).IsEqualTo(effectsCase.GetProperty("expectedCatalogueCount").GetInt32() + 3);
        await Assert.That(response.Effects.Take(35).Select(item => item.Id).SequenceEqual(RequestEffectCatalog.All.Select(item => item.Id))).IsTrue();
        await Assert.That(response.Effects[0].Count).IsEqualTo(2);
        string[] expectedDynamic = [.. effectsCase.GetProperty("expectedDynamic").EnumerateArray().Select(item => item.GetString()!)];
        await Assert.That(response.Effects.Skip(35).Select(item => item.Id).SequenceEqual(expectedDynamic)).IsTrue();
        await Assert.That(response.Effects.Skip(35).All(item => item.Category == "Compatibility")).IsTrue();
    }

    [Test]
    public async Task UnappliedKeysStayProductionDefaults(CancellationToken ct)
    {
        BehaviorResponse response = Build("defaults");
        await Assert.That(response.ModelRouting.Rewrites).IsEmpty();
        await Assert.That(response.ModelRouting.Compact.Enabled).IsFalse();
        await Assert.That(response.ModelRouting.Compact.SmallModel).IsNull();
        await Assert.That(response.ParameterHandling.ResponsesFiltersReplaceDefault).IsFalse();
        await Assert.That(response.ParameterHandling.ResponsesFilters).IsEmpty();
        await Assert.That(response.ParameterHandling.ResponsesOutputTokenFloor).IsEqualTo(16);
        await Assert.That(response.ParameterHandling.ChatMaxCompletionTokenModels).IsEmpty();
        await Assert.That(response.ContextManagement.Enabled).IsFalse();
        await Assert.That(response.ContextManagement.Models).IsEmpty();
        await Assert.That(response.ContextManagement.AutoCompactInput).IsFalse();
        await Assert.That(response.ContextManagement.DefaultCompactThreshold).IsEqualTo(50000);
    }

    [Test]
    public async Task StrategyOrderMatchesReferenceLists(CancellationToken ct)
    {
        BehaviorResponse response = Build("defaults");
        await Assert.That(response.Strategies.Messages.SequenceEqual(["native-messages", "responses-api", "chat-completions"])).IsTrue();
        await Assert.That(response.Strategies.Responses.SequenceEqual(["responses-passthrough", "responses-chat-completions"])).IsTrue();
        await Assert.That(response.Strategies.ChatCompletions.SequenceEqual(["chat-completions"])).IsTrue();
    }

    [Test]
    public async Task EmptyCatalogStateReportsAutoCorrectDisabled(CancellationToken ct)
    {
        JsonElement root = await FixtureRootAsync();
        BehaviorResponse response = Build("emptyCatalog");
        await Assert.That(response.ModelRouting.AutoCorrect.Enabled).IsEqualTo(
            root.GetProperty("emptyCatalog").GetProperty("expectedAutoCorrect").GetProperty("enabled").GetBoolean());
        await Assert.That(response.Effects.Count).IsEqualTo(35);
        await Assert.That(response.Effects.All(item => item.Count == 0)).IsTrue();
    }
}
