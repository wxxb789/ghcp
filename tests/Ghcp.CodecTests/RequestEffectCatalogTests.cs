using System.Text.Json;
using Ghcp.Features.RequestActivity;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class RequestEffectCatalogTests
{
    [Test]
    public async Task CatalogIdsAreUniqueNonEmptyOrderedWithValidCategoriesAndLabels(CancellationToken ct)
    {
        IReadOnlyList<RequestEffectDefinition> all = RequestEffectCatalog.All;
        await Assert.That(all.Count).IsEqualTo(35);
        await Assert.That(all.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count()).IsEqualTo(35);
        HashSet<string> categories = ["Model routing", "Recovery", "Strategy", "Translation", "Parameters", "Reasoning", "Output", "Tools", "Input", "Context"];
        foreach (RequestEffectDefinition definition in all)
        {
            await Assert.That(string.IsNullOrWhiteSpace(definition.Id)).IsFalse();
            await Assert.That(categories.Contains(definition.Category)).IsTrue().Because(definition.Category);
            await Assert.That(string.IsNullOrWhiteSpace(definition.Label)).IsFalse();
        }
    }

    [Test]
    public async Task CatalogMatchesPinnedReferenceFixture(CancellationToken ct)
    {
        using JsonDocument fixture = await ObservabilityEvidence.FixtureJsonAsync(
            ObservabilityEvidence.RequestActivityFixtures + "/effect-catalog.oracle.json", CancellationToken.None);
        JsonElement root = fixture.RootElement;
        await Assert.That(root.GetProperty("ghcProxyCommit").GetString()).IsEqualTo(ObservabilityEvidence.PinnedCommit);
        JsonElement definitions = root.GetProperty("definitions");
        await Assert.That(definitions.GetArrayLength()).IsEqualTo(RequestEffectCatalog.All.Count);
        for (int index = 0; index < RequestEffectCatalog.All.Count; index++)
        {
            RequestEffectDefinition actual = RequestEffectCatalog.All[index];
            JsonElement expected = definitions[index];
            await Assert.That(actual.Id).IsEqualTo(expected.GetProperty("id").GetString());
            await Assert.That(actual.Category).IsEqualTo(expected.GetProperty("category").GetString());
            await Assert.That(actual.Label).IsEqualTo(expected.GetProperty("label").GetString());
        }

        foreach (JsonElement row in root.GetProperty("modelTransforms").EnumerateArray())
        {
            string tag = row.GetProperty("tag").GetString()!;
            await Assert.That(RequestEffectCatalog.EffectForModelTransform(tag))
                .IsEqualTo(row.GetProperty("effect").GetString());
        }

        foreach (JsonElement row in root.GetProperty("strategies").EnumerateArray())
        {
            string protocol = row.GetProperty("protocol").GetString()!;
            string strategy = row.GetProperty("strategy").GetString()!;
            await Assert.That(RequestEffectCatalog.EffectForStrategy(protocol, strategy))
                .IsEqualTo(row.GetProperty("effect").GetString());
        }
    }

    [Test]
    public async Task ModelTagMappingCoversAllFiveTags(CancellationToken ct)
    {
        await Assert.That(RequestEffectCatalog.EffectForModelTransform("AUTO_CORRECT")).IsEqualTo("model.auto_correct");
        await Assert.That(RequestEffectCatalog.EffectForModelTransform("CONFIG_REWRITE")).IsEqualTo("model.config_rewrite");
        await Assert.That(RequestEffectCatalog.EffectForModelTransform("COMPACT")).IsEqualTo("model.compact_route");
        await Assert.That(RequestEffectCatalog.EffectForModelTransform("MODEL_RESOLVE")).IsEqualTo("model.family_fallback");
        await Assert.That(RequestEffectCatalog.EffectForModelTransform("OVERLOAD_FALLBACK")).IsEqualTo("model.overload_fallback");
    }

    [Test]
    public async Task SixStrategyCellsMapToTheirReferenceIds(CancellationToken ct)
    {
        await Assert.That(RequestEffectCatalog.EffectForStrategy("openai-chat", "chat-completions")).IsEqualTo("strategy.chat_completions");
        await Assert.That(RequestEffectCatalog.EffectForStrategy("anthropic-messages", "native-messages")).IsEqualTo("strategy.native_messages");
        await Assert.That(RequestEffectCatalog.EffectForStrategy("anthropic-messages", "responses-api")).IsEqualTo("strategy.responses_translation");
        await Assert.That(RequestEffectCatalog.EffectForStrategy("anthropic-messages", "chat-completions")).IsEqualTo("strategy.chat_fallback");
        await Assert.That(RequestEffectCatalog.EffectForStrategy("responses", "responses-passthrough")).IsEqualTo("strategy.responses_passthrough");
        await Assert.That(RequestEffectCatalog.EffectForStrategy("responses", "responses-chat-completions")).IsEqualTo("strategy.responses_chat_completions");
    }

    [Test]
    public async Task UnknownMappingsReturnNull(CancellationToken ct)
    {
        await Assert.That(RequestEffectCatalog.EffectForModelTransform("UNKNOWN")).IsNull();
        await Assert.That(RequestEffectCatalog.EffectForModelTransform("auto_correct")).IsNull();
        await Assert.That(RequestEffectCatalog.EffectForStrategy("responses", "native-messages")).IsNull();
        await Assert.That(RequestEffectCatalog.EffectForStrategy("openai-chat", "responses-passthrough")).IsNull();
    }

    [Test]
    public async Task BareCatalogIdNormalizesToCountOne(CancellationToken ct)
    {
        await Assert.That(RequestEffectNormalizer.TryNormalize("responses.phase_filtered", out string? id, out int count)).IsTrue();
        await Assert.That(id).IsEqualTo("responses.phase_filtered");
        await Assert.That(count).IsEqualTo(1);
    }

    [Test]
    public async Task CatalogIdSuffixNormalizesToPositiveCount(CancellationToken ct)
    {
        await Assert.That(RequestEffectNormalizer.TryNormalize("messages.thinking_blocks_filtered:2", out string? id, out int count)).IsTrue();
        await Assert.That(id).IsEqualTo("messages.thinking_blocks_filtered");
        await Assert.That(count).IsEqualTo(2);
        await Assert.That(RequestEffectNormalizer.TryNormalize("responses.phase_filtered:0", out _, out _)).IsFalse();
        await Assert.That(RequestEffectNormalizer.TryNormalize("responses.phase_filtered:1.5", out _, out _)).IsFalse();
        await Assert.That(RequestEffectNormalizer.TryNormalize("responses.phase_filtered:-1", out _, out _)).IsFalse();
    }

    [Test]
    public async Task LossyFieldIgnoredPreservedAsDynamicEffect(CancellationToken ct)
    {
        IReadOnlyDictionary<string, int> normalized = RequestEffectNormalizer.NormalizeAll(
            ["lossy_field_ignored:max_tokens", "lossy_field_ignored:messages[*].content[*].title"]);
        await Assert.That(normalized.Count).IsEqualTo(2);
        await Assert.That(normalized["lossy_field_ignored:max_tokens"]).IsEqualTo(1);
        await Assert.That(normalized["lossy_field_ignored:messages[*].content[*].title"]).IsEqualTo(1);
    }

    [Test]
    public async Task DeprecatedFieldUpgradedPreservedAsDynamicEffect(CancellationToken ct)
    {
        IReadOnlyDictionary<string, int> normalized = RequestEffectNormalizer.NormalizeAll(
            ["deprecated_field_upgraded:max_tokens", "deprecated_field_upgraded:max_tokens"]);
        await Assert.That(normalized["deprecated_field_upgraded:max_tokens"]).IsEqualTo(2);
    }

    [Test]
    public async Task GhcpOnlyChatAndStreamEffectsPreservedAndReferenceRenameAbsent(CancellationToken ct)
    {
        IReadOnlyDictionary<string, int> normalized = RequestEffectNormalizer.NormalizeAll(
        [
            "chat.max_tokens_defaulted",
            "chat.max_completion_tokens_defaulted",
            "chat.max_tokens_renamed",
            "stream_upstream_failed",
            "stream_frame_unprojectable",
            "responses.chat_translation_lossy",
        ]);
        await Assert.That(normalized.ContainsKey("chat.max_tokens_defaulted")).IsFalse();
        await Assert.That(normalized["chat.max_completion_tokens_defaulted"]).IsEqualTo(2);
        await Assert.That(normalized.ContainsKey("chat.max_tokens_renamed")).IsFalse();
        await Assert.That(normalized["stream_upstream_failed"]).IsEqualTo(1);
        await Assert.That(normalized["stream_frame_unprojectable"]).IsEqualTo(1);
        await Assert.That(normalized["responses.chat_translation_lossy"]).IsEqualTo(1);
    }

    [Test]
    public async Task InvalidAndOverlongEffectsAreDropped(CancellationToken ct)
    {
        IReadOnlyDictionary<string, int> normalized = RequestEffectNormalizer.NormalizeAll(
        [
            "Uppercase",
            "bad space",
            "bad:path with space",
            "bad\nnewline",
            "lossy_field_ignored:" + new string('a', 120),
            "lossy_field_ignored:bad space",
            "lossy_field_ignored:a\nb",
            "lossy_field_ignored:",
            "lossy_bad space",
            "lossy_Upper:x",
            "",
        ]);
        await Assert.That(normalized.Count).IsEqualTo(0);

        string head = "lossy_field_ignored:";
        string maxLengthId = head + new string('a', RequestActivityLimits.MaxDynamicEffectLength - head.Length);
        string overMaxLengthId = maxLengthId + "a";
        IReadOnlyDictionary<string, int> boundary = RequestEffectNormalizer.NormalizeAll([maxLengthId, overMaxLengthId]);
        await Assert.That(boundary.Count).IsEqualTo(1);
        await Assert.That(boundary[maxLengthId]).IsEqualTo(1);
        await Assert.That(boundary.ContainsKey(overMaxLengthId)).IsFalse();
    }

    [Test]
    public async Task BehaviorListOrderIsCatalogueThenSortedDynamic(CancellationToken ct)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["model.auto_correct"] = 2,
            ["custom.dynamic"] = 1,
            ["lossy_field_ignored:path"] = 1,
            ["aaa.dynamic"] = 1,
        };
        IReadOnlyList<(string Id, string Category, string Label, int Count)> effects =
            RequestEffectCatalog.ResolveBehaviorEffects(counts);
        await Assert.That(effects.Count).IsEqualTo(38);
        await Assert.That(effects.Take(35).Select(item => item.Id).SequenceEqual(RequestEffectCatalog.All.Select(item => item.Id))).IsTrue();
        await Assert.That(effects[0].Count).IsEqualTo(2);
        await Assert.That(effects[35].Id).IsEqualTo("aaa.dynamic");
        await Assert.That(effects[35].Category).IsEqualTo("Compatibility");
        await Assert.That(effects[35].Label).IsEqualTo("aaa.dynamic");
        await Assert.That(effects[36].Id).IsEqualTo("custom.dynamic");
        await Assert.That(effects[37].Id).IsEqualTo("lossy_field_ignored:path");
    }
}
