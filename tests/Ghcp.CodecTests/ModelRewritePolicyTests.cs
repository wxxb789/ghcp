using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelRoutingPolicy;

namespace Ghcp.CodecTests;

public sealed class ModelRewritePolicyTests
{
    private static async Task<(JsonElement Root, ModelCatalog Catalog)> LoadAsync(CancellationToken ct)
    {
        JsonElement root = ModelRoutingFixture.Read("rewrites.cases.json");
        ModelCatalog catalog = await ModelRoutingFixture.CreateCatalogAsync(root.GetProperty("catalog"), ct);
        return (root, catalog);
    }

    private static List<ModelRewrite> Rules(JsonElement fixtureCase) =>
        fixtureCase.GetProperty("rules").EnumerateArray()
            .Select(static rule => new ModelRewrite(
                rule.GetProperty("from").GetString()!,
                rule.GetProperty("to").GetString()!))
            .ToList();

    private static async Task<ModelRewriteResult> AssertCaseAsync(
        string caseName,
        CancellationToken ct)
    {
        (JsonElement root, ModelCatalog catalog) = await LoadAsync(ct);
        JsonElement fixtureCase = root.GetProperty("cases").GetProperty(caseName);
        string request = fixtureCase.GetProperty("request").GetString()!;
        ModelRewriteResult result = ModelRewritePolicy.Apply(request, Rules(fixtureCase), catalog);
        JsonElement expected = fixtureCase.GetProperty("expected");

        await Assert.That(result.OriginalModel).IsEqualTo(request).Because(caseName);
        await Assert.That(result.Model).IsEqualTo(expected.GetProperty("model").GetString()).Because(caseName);
        await Assert.That(result.Reason.ToString()).IsEqualTo(expected.GetProperty("reason").GetString()).Because(caseName);

        JsonElement steps = expected.GetProperty("steps");
        if (steps.GetArrayLength() == 0)
        {
            await Assert.That(result.Step).IsNull().Because(caseName);
        }
        else
        {
            await Assert.That(steps.GetArrayLength()).IsEqualTo(1).Because(caseName);
            JsonElement step = steps[0];
            await Assert.That(result.Step).IsNotNull().Because(caseName);
            await Assert.That(result.Step!.TagText).IsEqualTo(step.GetProperty("tag").GetString()).Because(caseName);
            await Assert.That(result.Step.From).IsEqualTo(step.GetProperty("from").GetString()).Because(caseName);
            await Assert.That(result.Step.To).IsEqualTo(step.GetProperty("to").GetString()).Because(caseName);
        }

        return result;
    }

    [Test, Timeout(10_000)]
    public async Task ExactRuleMatch(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("exact-rule", ct);
        await Assert.That(result.Reason).IsEqualTo(ModelRewriteReason.ConfigRewrite);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GlobStarMatchesSuffixAndPrefix(CancellationToken ct)
    {
        await AssertCaseAsync("glob-suffix", ct);
        await AssertCaseAsync("glob-prefix", ct);
        await Assert.That(ModelGlob.Matches("legacy-*", "legacy-model")).IsTrue();
        await Assert.That(ModelGlob.Matches("*-model", "legacy-model")).IsTrue();
        await Assert.That(ModelGlob.Matches("legacy-*", "other-model")).IsFalse();
        await Assert.That(ModelGlob.Matches("*-model", "legacy-other")).IsFalse();
        await Assert.That(ModelGlob.Matches("*", "anything")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FirstMatchingRuleWins(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("first-match-wins", ct);
        await Assert.That(result.Model).IsEqualTo("gpt-4.1");
        await Assert.That(result.Step!.From).IsEqualTo("multi-x");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoMatchPassesThrough(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("no-match", ct);
        await Assert.That(result.Reason).IsEqualTo(ModelRewriteReason.None);
        await Assert.That(result.Step).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RuleTargetIsDashDotNormalized(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("rule-target-normalized", ct);
        await Assert.That(result.Model).IsEqualTo("gpt-4.1");
        await Assert.That(result.Step!.To).IsEqualTo("gpt-4.1");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownRuleTargetKeptVerbatim(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("unknown-rule-target", ct);
        await Assert.That(result.Model).IsEqualTo("ghost-model");
        await Assert.That(result.Reason).IsEqualTo(ModelRewriteReason.ConfigRewrite);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BuiltInDashDotAutoCorrect(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("builtin-autocorrect", ct);
        await Assert.That(result.Reason).IsEqualTo(ModelRewriteReason.AutoCorrect);
        await Assert.That(result.Step!.TagText).IsEqualTo("AUTO_CORRECT");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RuleMatchPrecedesBuiltInNormalization(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("rule-precedes-normalization", ct);
        await Assert.That(result.Reason).IsEqualTo(ModelRewriteReason.ConfigRewrite);
        await Assert.That(result.Model).IsEqualTo("ghost-model");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GlobDotIsLiteral(CancellationToken ct)
    {
        await AssertCaseAsync("glob-dot-literal-nonmatch", ct);
        await AssertCaseAsync("glob-dot-literal-match", ct);
        await Assert.That(ModelGlob.Matches("gpt-4?1", "gpt-4.1")).IsFalse();
        await Assert.That(ModelGlob.Matches("gpt-4?1", "gpt-4?1")).IsTrue();
        await Assert.That(ModelGlob.Matches("a[bc]", "ab")).IsFalse();
        await Assert.That(ModelGlob.Matches("a[bc]", "a[bc]")).IsTrue();
        await Assert.That(ModelGlob.Matches("a+b*", "a+b-tail")).IsTrue();
        await Assert.That(ModelGlob.Matches("a+b*", "aab-tail")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonGlobExactPattern(CancellationToken ct)
    {
        await AssertCaseAsync("non-glob-exact-nonmatch", ct);
        await AssertCaseAsync("non-glob-exact-match", ct);
        await Assert.That(ModelGlob.Matches("gpt-4.1", "gpt-4.10")).IsFalse();
        await Assert.That(ModelGlob.Matches("gpt-4.1", "gpt-4.1")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EmptyRulesNoOp(CancellationToken ct)
    {
        ModelRewriteResult result = await AssertCaseAsync("empty-rules", ct);
        await Assert.That(result.Reason).IsEqualTo(ModelRewriteReason.None);
        await Assert.That(result.Step).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StepsCarryOriginalFromToAndTag(CancellationToken ct)
    {
        ModelRewriteResult rewrite = await AssertCaseAsync("exact-rule", ct);
        await Assert.That(rewrite.OriginalModel).IsEqualTo("legacy-model");
        await Assert.That(rewrite.Model).IsEqualTo("gpt-4.1");
        await Assert.That(rewrite.Step!.From).IsEqualTo("legacy-model");
        await Assert.That(rewrite.Step.To).IsEqualTo("gpt-4.1");
        await Assert.That(rewrite.Step.TagText).IsEqualTo("CONFIG_REWRITE");

        ModelRewriteResult corrected = await AssertCaseAsync("builtin-autocorrect", ct);
        await Assert.That(corrected.OriginalModel).IsEqualTo("gpt-4-1");
        await Assert.That(corrected.Step!.From).IsEqualTo("gpt-4-1");
        await Assert.That(corrected.Step.To).IsEqualTo("gpt-4.1");
        await Assert.That(corrected.Step.TagText).IsEqualTo("AUTO_CORRECT");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
