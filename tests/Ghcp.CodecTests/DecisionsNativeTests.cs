using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotDecisionsWire;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsNativeTests
{
    private static readonly CopilotDecisionsAdapter Adapter = new();

    private static DecisionRequest Request(string json) =>
        Ghcp.Features.Decisions.DecisionsRequestValidator.Validate(Encoding.UTF8.GetBytes(json), "application/json");

    private static string Build(DecisionRequest request, string model, string rawJson) =>
        Encoding.UTF8.GetString(Adapter.BuildRequest(request, model, Encoding.UTF8.GetBytes(rawJson)).Span);

    private static string DecodeRaw(DecisionRequest request, string upstreamJson)
    {
        _ = Adapter.DecodeResponse(request, Encoding.UTF8.GetBytes(upstreamJson), out ReadOnlyMemory<byte> raw);
        return Encoding.UTF8.GetString(raw.Span);
    }

    private static ProxyError RequireDecodeError(DecisionRequest request, string upstreamJson)
    {
        try
        {
            _ = Adapter.DecodeResponse(request, Encoding.UTF8.GetBytes(upstreamJson), out _);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected an upstream response error");
    }

    private static string PredicateQuestion(string? name = null) =>
        name is null
            ? """{"type":"predicate","instructions":"q"}"""
            : $$"""{"type":"predicate","instructions":"q","name":"{{name}}"}""";

    private static string RequestJson(params string[] questions) =>
        $$"""{"model":"old","input":"x","questions":[{{string.Join(',', questions)}}]}""";

    private static string NativeResponse(string answerName, string type = "predicate")
    {
        string name = answerName is null ? string.Empty : ",\"name\":\"" + answerName + "\"";
        return "{\"model\":\"m\",\"usage\":{\"input_tokens\":1,\"output_tokens\":2},\"answers\":[{\"type\":\"" +
            type + "\"" + name + ",\"probability\":0.5}]}";
    }

    [Test]
    public async Task PlaceholderMissingNameAssignedQuestionIndex(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion(), PredicateQuestion("keep")));
        using JsonDocument built = JsonDocument.Parse(Build(request, "resolved", RequestJson(PredicateQuestion(), PredicateQuestion("keep"))));
        JsonElement questions = built.RootElement.GetProperty("questions");
        await Assert.That(questions[0].GetProperty("name").GetString()).IsEqualTo("q0");
        await Assert.That(questions[1].GetProperty("name").GetString()).IsEqualTo("keep");
    }

    [Test]
    public async Task PlaceholderEmptyNameAssigned(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion(string.Empty));
        DecisionRequest request = Request(raw);
        using JsonDocument built = JsonDocument.Parse(Build(request, "m", raw));
        await Assert.That(built.RootElement.GetProperty("questions")[0].GetProperty("name").GetString()).IsEqualTo("q0");
        await Assert.That(DecodeRaw(request, NativeResponse("q0"))).Contains("\"name\":\"\"");
    }

    [Test]
    public async Task PlaceholderDuplicateNameAssignedUnique(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion("dup"), PredicateQuestion("dup"));
        DecisionRequest request = Request(raw);
        using JsonDocument built = JsonDocument.Parse(Build(request, "m", raw));
        JsonElement questions = built.RootElement.GetProperty("questions");
        await Assert.That(questions[0].GetProperty("name").GetString()).IsEqualTo("dup");
        await Assert.That(questions[1].GetProperty("name").GetString()).IsEqualTo("q1");
    }

    [Test]
    public async Task PlaceholderCollisionPrefixesUnderscoreUntilUnique(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion("q1"), PredicateQuestion(), PredicateQuestion("_q1"));
        DecisionRequest request = Request(raw);
        NativeDecisionPlaceholders.Plan plan = NativeDecisionPlaceholders.Build(request);
        await Assert.That(plan.Names[1]).IsEqualTo("__q1");
        using JsonDocument built = JsonDocument.Parse(Build(request, "m", raw));
        await Assert.That(built.RootElement.GetProperty("questions")[1].GetProperty("name").GetString())
            .IsEqualTo("__q1");
    }

    [Test]
    public async Task PlaceholderNamesKeptUnchanged(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion("alpha"), PredicateQuestion("beta"));
        DecisionRequest request = Request(raw);
        NativeDecisionPlaceholders.Plan plan = NativeDecisionPlaceholders.Build(request);
        await Assert.That(plan.Placeholders).IsEmpty();
        await Assert.That(plan.Names.All(static name => name is null)).IsTrue();
        await Assert.That(Build(request, "old", raw)).IsEqualTo(raw);
    }

    [Test]
    public async Task PlaceholderRestoredInAnswers(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion("dup"), PredicateQuestion("dup"));
        DecisionRequest request = Request(raw);
        string upstream =
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"dup","probability":0.5},{"type":"predicate","name":"q1","probability":0.25}]}""";
        string restored = DecodeRaw(request, upstream);
        using JsonDocument parsed = JsonDocument.Parse(restored);
        await Assert.That(parsed.RootElement.GetProperty("answers")[1].GetProperty("name").GetString())
            .IsEqualTo("dup");
    }

    [Test]
    public async Task OmittedNameRestoresNull(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion());
        DecisionRequest request = Request(raw);
        string restored = DecodeRaw(request, NativeResponse("q0"));
        using JsonDocument parsed = JsonDocument.Parse(restored);
        JsonElement name = parsed.RootElement.GetProperty("answers")[0].GetProperty("name");
        await Assert.That(name.ValueKind).IsEqualTo(JsonValueKind.Null);
    }

    [Test]
    public async Task NativeResponsePreservesUnknownFieldsRaw(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion());
        DecisionRequest request = Request(raw);
        const string upstream =
            """{ "model" : "m", "usage": {"input_tokens":1,"output_tokens":2,"extra":1.0}, "answers": [ {"type":"predicate","name":"q0","probability":0.5,"unknown":{"z":1e2}} ], "extraRoot": true }""";
        string restored = DecodeRaw(request, upstream);
        string expected = upstream.Replace("\"name\":\"q0\"", "\"name\":null", StringComparison.Ordinal);
        await Assert.That(restored).IsEqualTo(expected);
    }

    [Test]
    public async Task NativeResponseMissingAnswerRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion(), PredicateQuestion("keep")));
        ProxyError error = RequireDecodeError(request,
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"q0"}]}""");
        await AssertInvalidShape(error);
    }

    [Test]
    public async Task NativeResponseExtraAnswerRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion()));
        ProxyError error = RequireDecodeError(request,
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"q0"},{"type":"predicate","name":"extra"}]}""");
        await AssertInvalidShape(error);
    }

    [Test]
    public async Task NativeResponseInvalidAnswerTypeRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion()));
        ProxyError error = RequireDecodeError(request,
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"box","name":"q0"}]}""");
        await AssertInvalidShape(error);
    }

    [Test]
    public async Task NativeResponseMissingModelRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion()));
        ProxyError error = RequireDecodeError(request,
            """{"usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"q0"}]}""");
        await AssertInvalidShape(error);
    }

    [Test]
    public async Task NativeResponseEmptyAnswersRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion()));
        ProxyError error = RequireDecodeError(request,
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[]}""");
        await AssertInvalidShape(error);
    }

    [Test]
    public async Task NativeResponseUsageInvalidRejected(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion()));
        ProxyError negative = RequireDecodeError(request,
            """{"model":"m","usage":{"input_tokens":-1,"output_tokens":2},"answers":[{"type":"predicate","name":"q0"}]}""");
        await AssertInvalidShape(negative);
        ProxyError fractional = RequireDecodeError(request,
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":1.5},"answers":[{"type":"predicate","name":"q0"}]}""");
        await AssertInvalidShape(fractional);
    }

    [Test]
    public async Task NativeRequestRewritesModelOnly(CancellationToken ct)
    {
        _ = ct;
        const string raw = """{"model":"old","input":"x","questions":[{"type":"predicate","instructions":"q","name":"keep"}]}""";
        DecisionRequest request = Request(raw);
        const string expected = """{"model":"new","input":"x","questions":[{"type":"predicate","instructions":"q","name":"keep"}]}""";
        await Assert.That(Build(request, "new", raw)).IsEqualTo(expected);
    }

    [Test]
    public async Task NativeRequestPreservesPublicFields(CancellationToken ct)
    {
        _ = ct;
        const string raw =
            """{"model":"old","input":[{"type":"message","role":"user","content":"hi"}],"questions":[{"type":"predicate","instructions":"q","name":"keep"}],"safety_identifier":"s","prompt_cache_key":"k","prompt_cache_options":{"mode":"explicit","ttl":"30m"}}""";
        DecisionRequest request = Request(raw);
        string expected = raw.Replace("\"old\"", "\"new\"", StringComparison.Ordinal);
        await Assert.That(Build(request, "new", raw)).IsEqualTo(expected);
    }

    [Test]
    public async Task NativeAnswerOrderPreserved(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion("a"), PredicateQuestion("b"));
        DecisionRequest request = Request(raw);
        const string upstream =
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"choice","name":"b"},{"type":"predicate","name":"a"}]}""";
        string restored = DecodeRaw(request, upstream);
        using JsonDocument parsed = JsonDocument.Parse(restored);
        JsonElement answers = parsed.RootElement.GetProperty("answers");
        await Assert.That(answers[0].GetProperty("type").GetString()).IsEqualTo("choice");
        await Assert.That(answers[0].GetProperty("name").GetString()).IsEqualTo("b");
        await Assert.That(answers[1].GetProperty("type").GetString()).IsEqualTo("predicate");
    }

    [Test]
    public async Task NativeRefusalAnswerRestored(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion("dup"), PredicateQuestion("dup"));
        DecisionRequest request = Request(raw);
        string restored = DecodeRaw(request,
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"dup"},{"type":"refusal","name":"q1"}]}""");
        using JsonDocument parsed = JsonDocument.Parse(restored);
        JsonElement answer = parsed.RootElement.GetProperty("answers")[1];
        await Assert.That(answer.GetProperty("type").GetString()).IsEqualTo("refusal");
        await Assert.That(answer.GetProperty("name").GetString()).IsEqualTo("dup");
    }

    [Test]
    public async Task NativeAnswerWithoutNameUntouched(CancellationToken ct)
    {
        _ = ct;
        string raw = RequestJson(PredicateQuestion());
        DecisionRequest request = Request(raw);
        const string upstream =
            """{"model":"m","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","probability":0.5}]}""";
        await Assert.That(DecodeRaw(request, upstream)).IsEqualTo(upstream);
    }

    [Test]
    public async Task NativeResponseMalformedJsonIs502(CancellationToken ct)
    {
        _ = ct;
        DecisionRequest request = Request(RequestJson(PredicateQuestion()));
        ProxyError error = RequireDecodeError(request, "not-json");
        await Assert.That(error.HttpStatus).IsEqualTo(502);
        await Assert.That(error.Kind).IsEqualTo(ProxyErrorKind.TranslationFailure);
        await Assert.That(error.Code).IsEqualTo("invalid_upstream_decisions_response");
        await Assert.That(error.Message).IsEqualTo("Upstream decisions response was not valid JSON.");
    }

    private static async Task AssertInvalidShape(ProxyError error)
    {
        await Assert.That(error.HttpStatus).IsEqualTo(502);
        await Assert.That(error.Kind).IsEqualTo(ProxyErrorKind.TranslationFailure);
        await Assert.That(error.Code).IsEqualTo("invalid_upstream_decisions_response");
        await Assert.That(error.Message).IsEqualTo("Upstream decisions response has an invalid shape.");
    }
}
