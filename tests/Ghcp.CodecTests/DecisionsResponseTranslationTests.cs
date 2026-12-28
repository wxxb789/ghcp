using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotSystemOneWire;
using Ghcp.Features.Decisions;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsResponseTranslationTests
{
    private const string Predicate = """{"type":"predicate","instructions":"q"}""";
    private const string Choice = """{"type":"choice","instructions":"q","choices":[{"value":"a"},{"value":true}]}""";
    private const string Score = """{"type":"score","instructions":"q","levels":[{"label":"low"},{"label":"high"}]}""";

    private static DecisionRequestMap.TranslationResult Translation(params string[] questions) =>
        DecisionRequestMap.Build(
            Ghcp.Features.Decisions.DecisionsRequestValidator.Validate(
                Encoding.UTF8.GetBytes($$"""{"model":"m","input":"x","questions":[{{string.Join(',', questions)}}]}"""),
                "application/json"),
            "m");

    private static DecisionResponse Translate(DecisionRequestMap.TranslationResult translation, string upstream) =>
        DecisionResponseMap.Translate(translation, Encoding.UTF8.GetBytes(upstream));

    private static ProxyError RequireError(DecisionRequestMap.TranslationResult translation, string upstream)
    {
        try
        {
            _ = Translate(translation, upstream);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected a response translation error");
    }

    private static string Response(string answers, string usage = """{"input_tokens":1,"output_tokens":2}""") =>
        $$"""{"model":"m","answers":{{answers}},"usage":{{usage}}}""";

    [Test]
    public async Task PredicateAnswerMapsProbability(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation =
            Translation("""{"type":"predicate","name":"safe","instructions":"q"}""");
        DecisionResponse response = Translate(translation,
            Response("""{"q0":{"type":"noul","noul":0.75}}"""));
        DecisionAnswer answer = response.Answers.Single();
        await Assert.That(answer.Kind).IsEqualTo(DecisionAnswer.AnswerKind.Predicate);
        await Assert.That(answer.Name).IsEqualTo("safe");
        await Assert.That(answer.Probability).IsEqualTo(0.75);
    }

    [Test]
    public async Task ChoiceAnswerMapsValueAndOrderedProbabilities(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Choice);
        DecisionResponse response = Translate(translation,
            Response("""{"q0":{"type":"choice","choice":"c1","confidence":0.8,"probabilities":{"c1":0.75,"c0":0.25}}}"""));
        DecisionAnswer answer = response.Answers.Single();
        await Assert.That(answer.Kind).IsEqualTo(DecisionAnswer.AnswerKind.Choice);
        await Assert.That(answer.ChoiceIsBoolean).IsTrue();
        await Assert.That(answer.ChoiceBoolean).IsTrue();
        await Assert.That(answer.Confidence).IsEqualTo(0.8);
        await Assert.That(answer.ChoiceProbabilities.Count).IsEqualTo(2);
        await Assert.That(answer.ChoiceProbabilities[0].IsBoolean).IsFalse();
        await Assert.That(answer.ChoiceProbabilities[0].StringValue).IsEqualTo("a");
        await Assert.That(answer.ChoiceProbabilities[0].Probability).IsEqualTo(0.25);
        await Assert.That(answer.ChoiceProbabilities[1].IsBoolean).IsTrue();
        await Assert.That(answer.ChoiceProbabilities[1].BooleanValue).IsTrue();
        await Assert.That(answer.ChoiceProbabilities[1].Probability).IsEqualTo(0.75);
    }

    [Test]
    public async Task ChoiceProbabilitiesMismatchRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Choice);
        ProxyError error = RequireError(translation,
            Response("""{"q0":{"type":"choice","choice":"c0","confidence":0.8,"probabilities":{"c0":1.0}}}"""));
        await AssertTranslationError(error, "Upstream choice answer for q0 has mismatched probabilities.");
    }

    [Test]
    public async Task ChoiceSelectedUnknownRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Choice);
        ProxyError error = RequireError(translation,
            Response("""{"q0":{"type":"choice","choice":"c9","confidence":0.8,"probabilities":{"c0":0.5,"c1":0.5}}}"""));
        await AssertTranslationError(error, "Upstream choice answer for q0 selected an unknown choice.");
    }

    [Test]
    public async Task ScoreAnswerMapsValuesAndLabels(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Score);
        DecisionResponse response = Translate(translation,
            Response("""{"q0":{"type":"score","score":2.5,"confidence":0.9,"legend":{},"probabilities":{"0":0.1,"1":0.9}}}"""));
        DecisionAnswer answer = response.Answers.Single();
        await Assert.That(answer.Kind).IsEqualTo(DecisionAnswer.AnswerKind.Score);
        await Assert.That(answer.Score).IsEqualTo(2.5);
        await Assert.That(answer.Confidence).IsEqualTo(0.9);
        await Assert.That(answer.ScoreProbabilities.Select(static p => p.Value).SequenceEqual([0, 1])).IsTrue();
        await Assert.That(answer.ScoreProbabilities[0].Label).IsEqualTo("low");
        await Assert.That(answer.ScoreProbabilities[1].Label).IsEqualTo("high");
        await Assert.That(answer.ScoreProbabilities[1].Probability).IsEqualTo(0.9);
    }

    [Test]
    public async Task ScoreProbabilitiesMismatchRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Score);
        ProxyError error = RequireError(translation,
            Response("""{"q0":{"type":"score","score":1.0,"confidence":0.9,"legend":{},"probabilities":{"0":1.0}}}"""));
        await AssertTranslationError(error, "Upstream score answer for questions[0] has mismatched probabilities.");
    }

    [Test]
    public async Task RefusalAnswerMapsName(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation =
            Translation("""{"type":"predicate","name":"safe","instructions":"q"}""");
        DecisionResponse response = Translate(translation, Response("""{"q0":{"type":"refusal"}}"""));
        DecisionAnswer answer = response.Answers.Single();
        await Assert.That(answer.Kind).IsEqualTo(DecisionAnswer.AnswerKind.Refusal);
        await Assert.That(answer.Name).IsEqualTo("safe");
    }

    [Test]
    public async Task WrongAnswerTypeRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate);
        ProxyError error = RequireError(translation,
            Response("""{"q0":{"type":"choice","choice":"x","confidence":0.5,"probabilities":{}}}"""));
        await AssertTranslationError(error, "Upstream answer for questions[0] is not a predicate answer.");
    }

    [Test]
    public async Task MissingAnswerRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate, Predicate);
        ProxyError error = RequireError(translation, Response("""{"q0":{"type":"noul","noul":0.5}}"""));
        await AssertTranslationError(error, "Upstream decisions response has missing or extra answers.");
    }

    [Test]
    public async Task ExtraAnswerRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate);
        ProxyError error = RequireError(translation,
            Response("""{"q0":{"type":"noul","noul":0.5},"q1":{"type":"noul","noul":0.5}}"""));
        await AssertTranslationError(error, "Upstream decisions response has missing or extra answers.");
    }

    [Test]
    public async Task AnswerOrderFollowsQuestions(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(
            """{"type":"predicate","name":"p","instructions":"q"}""",
            """{"type":"choice","name":"c","instructions":"q","choices":[{"value":"a"},{"value":true}]}""",
            """{"type":"score","name":"s","instructions":"q","levels":[{"label":"low"},{"label":"high"}]}""");
        string upstream = Response(
            """{"q2":{"type":"score","score":1.0,"confidence":0.5,"legend":{},"probabilities":{"0":0.5,"1":0.5}},"q0":{"type":"noul","noul":0.5},"q1":{"type":"choice","choice":"c0","confidence":0.5,"probabilities":{"c0":0.5,"c1":0.5}}}""");
        DecisionResponse response = Translate(translation, upstream);
        await Assert.That(response.Answers.Select(static a => a.Kind).SequenceEqual(
            [DecisionAnswer.AnswerKind.Predicate, DecisionAnswer.AnswerKind.Choice, DecisionAnswer.AnswerKind.Score]))
            .IsTrue();
        await Assert.That(response.Answers.Select(static a => a.Name).SequenceEqual(["p", "c", "s"])).IsTrue();
    }

    [Test]
    public async Task UsageDetailsDefaultZeros(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate);
        DecisionResponse response = Translate(translation, Response(
            """{"q0":{"type":"noul","noul":0.5}}""", """{"input_tokens":3,"output_tokens":4}"""));
        await Assert.That(response.Usage.InputTokens).IsEqualTo(3);
        await Assert.That(response.Usage.OutputTokens).IsEqualTo(4);
        await Assert.That(response.Usage.CachedTokens).IsEqualTo(0);
        await Assert.That(response.Usage.CacheWriteTokens).IsEqualTo(0);
        await Assert.That(response.Usage.ReasoningTokens).IsEqualTo(0);
    }

    [Test]
    public async Task UsageDetailsFromUpstream(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate);
        DecisionResponse response = Translate(translation, Response(
            """{"q0":{"type":"noul","noul":0.5}}""",
            """{"input_tokens":3,"output_tokens":4,"cached_tokens":5,"cache_write_tokens":6,"reasoning_tokens":7}"""));
        await Assert.That(response.Usage.CachedTokens).IsEqualTo(5);
        await Assert.That(response.Usage.CacheWriteTokens).IsEqualTo(6);
        await Assert.That(response.Usage.ReasoningTokens).IsEqualTo(7);
    }

    [Test]
    public async Task UsageTotalIsInputPlusOutput(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate);
        DecisionResponse response = Translate(translation, Response(
            """{"q0":{"type":"noul","noul":0.5}}""", """{"input_tokens":7,"output_tokens":5}"""));
        await Assert.That(response.Usage.TotalTokens).IsEqualTo(12);
        using JsonDocument written = JsonDocument.Parse(DecisionsResponseWriter.Write(response));
        await Assert.That(written.RootElement.GetProperty("usage").GetProperty("total_tokens").GetInt32())
            .IsEqualTo(12);
        await Assert.That(written.RootElement.GetProperty("usage").GetProperty("input_tokens_details")
            .GetProperty("cached_tokens").GetInt32()).IsEqualTo(0);
    }

    [Test]
    public async Task UpstreamInvalidJsonOrShapeReturns502(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate);
        ProxyError malformed = RequireError(translation, "not-json");
        await AssertTranslationError(malformed, "Upstream decisions response was not valid JSON.");
        ProxyError shape = RequireError(translation, """{"model":"m","answers":[],"usage":{"input_tokens":1,"output_tokens":2}}""");
        await AssertTranslationError(shape, "Upstream decisions response has an invalid shape.");
    }

    [Test]
    public async Task UnknownTranslatedFieldsDroppedLikeReference(CancellationToken ct)
    {
        _ = ct;
        DecisionRequestMap.TranslationResult translation = Translation(Predicate);
        DecisionResponse response = Translate(translation,
            """{"model":"m","answers":{"q0":{"type":"noul","noul":0.5,"extraAnswer":1}},"usage":{"input_tokens":1,"output_tokens":2,"extraUsage":true},"extraRoot":{"x":1}}""");
        using JsonDocument written = JsonDocument.Parse(DecisionsResponseWriter.Write(response));
        JsonElement root = written.RootElement;
        await Assert.That(root.TryGetProperty("extraRoot", out _)).IsFalse();
        await Assert.That(root.EnumerateObject().Select(static p => p.Name).SequenceEqual(["answers", "model", "usage"]))
            .IsTrue();
        JsonElement answer = root.GetProperty("answers")[0];
        await Assert.That(answer.EnumerateObject().Select(static p => p.Name).SequenceEqual(["type", "name", "probability"]))
            .IsTrue();
        await Assert.That(root.GetProperty("usage").TryGetProperty("extraUsage", out _)).IsFalse();
    }

    private static async Task AssertTranslationError(ProxyError error, string message)
    {
        await Assert.That(error.HttpStatus).IsEqualTo(502);
        await Assert.That(error.Kind).IsEqualTo(ProxyErrorKind.TranslationFailure);
        await Assert.That(error.Code).IsEqualTo("invalid_upstream_decisions_response");
        await Assert.That(error.Message).IsEqualTo(message);
    }
}
