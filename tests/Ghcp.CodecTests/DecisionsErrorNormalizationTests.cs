using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotSystemOneWire;
using Ghcp.Features.Decisions;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsErrorNormalizationTests
{
    private const string Fallback = "Failed to create decisions response";

    private static DecisionRequestMap.TranslationResult Translation() =>
        DecisionRequestMap.Build(
            DecisionsRequestValidator.Validate(
                Encoding.UTF8.GetBytes(
                    """{"model":"m","input":"x","questions":[{"type":"predicate","instructions":"q"},{"type":"choice","instructions":"q","choices":[{"value":"a"},{"value":"b"}]},{"type":"score","instructions":"q","levels":[{"label":"l0"},{"label":"l1"}]}]}"""),
                "application/json"),
            "m");

    private static ProxyError Normalize(
        int status,
        string body,
        string? retryAfter = null,
        DecisionRequestMap.TranslationResult? translation = null) =>
        DecisionErrorNormalizer.NormalizeDecisions(
            status, body, Fallback, retryAfter, (translation ?? Translation()).Questions);

    private static ProxyError NormalizeNative(int status, string body, string? retryAfter = null) =>
        DecisionErrorNormalizer.NormalizeSystemOne(status, body, "Failed to create System One response", retryAfter);

    private static JsonDocument ErrorJson(ProxyError error)
    {
        using JsonDocument document = JsonDocument.Parse(error.UpstreamBody!);
        return JsonDocument.Parse(document.RootElement.GetRawText());
    }

    [Test]
    public async Task ErrorTypeByStatus(CancellationToken ct)
    {
        _ = ct;
        (int Status, string Type)[] cases =
        [
            (401, "authentication_error"),
            (403, "permission_error"),
            (404, "not_found_error"),
            (408, "timeout_error"),
            (429, "rate_limit_error"),
            (529, "overloaded_error"),
            (500, "server_error"),
            (503, "server_error"),
            (400, "invalid_request_error"),
        ];
        foreach ((int status, string type) in cases)
        {
            ProxyError error = Normalize(status, """{"error":{"message":"boom"}}""");
            using JsonDocument body = ErrorJson(error);
            await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
                .IsEqualTo(type).Because(status.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Test]
    public async Task MessageBounded500(CancellationToken ct)
    {
        _ = ct;
        string longMessage = new('a', 501);
        string body = "{\"error\":{\"message\":\"" + longMessage + "\"}}";
        ProxyError error = Normalize(400, body);
        await Assert.That(error.Message).IsEqualTo(new string('a', 500) + "…");
        ProxyError blank = Normalize(400, """{"error":{"message":"   "}}""");
        await Assert.That(blank.Message).IsEqualTo(Fallback);
    }

    [Test]
    public async Task StateParamMapsToInput(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = Normalize(400, """{"error":{"message":"bad","param":"state"}}""");
        await Assert.That(error.Param).IsEqualTo("input");
        using JsonDocument body = ErrorJson(error);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("param").GetString()).IsEqualTo("input");
    }

    [Test]
    public async Task QuestionParamMapsToIndex(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = Normalize(400, """{"error":{"message":"bad","param":"questions.q1"}}""");
        await Assert.That(error.Param).IsEqualTo("questions[1]");
    }

    [Test]
    public async Task ChoiceAndLevelPathsMapped(CancellationToken ct)
    {
        _ = ct;
        ProxyError choice = Normalize(
            400, """{"error":{"message":"bad","param":"questions.q1.criteria.c1"}}""");
        await Assert.That(choice.Param).IsEqualTo("questions[1].choices[1]");
        ProxyError level = Normalize(
            400, """{"error":{"message":"bad","param":"questions.q2.criteria.1"}}""");
        await Assert.That(level.Param).IsEqualTo("questions[2].levels[1]");
        ProxyError unknownCriterion = Normalize(
            400, """{"error":{"message":"bad","param":"questions.q1.criteria.c9"}}""");
        await Assert.That(unknownCriterion.Param).IsEqualTo("questions[1]");
    }

    [Test]
    public async Task UnsafeParamAndCodeDropped(CancellationToken ct)
    {
        _ = ct;
        ProxyError unsafeError = Normalize(
            400, """{"error":{"message":"bad","param":"bad path!","code":"bad code!"}}""");
        await Assert.That(unsafeError.Param).IsNull();
        await Assert.That(unsafeError.Code).IsNull();
        ProxyError safe = Normalize(
            400, """{"error":{"message":"bad","code":"safe_code-1:x.y"}}""");
        await Assert.That(safe.Code).IsEqualTo("safe_code-1:x.y");
    }

    [Test]
    public async Task StringDetailQuestionRewritten(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = Normalize(
            400, """{"detail":"invalid TypeSafe request: question \"q0\" is bad"}""");
        await Assert.That(error.Message).IsEqualTo("invalid decisions request: questions[0] is bad");
        await Assert.That(error.Param).IsEqualTo("questions[0]");
    }

    [Test]
    public async Task ArrayDetailMapsQuestionPathsOrdered(CancellationToken ct)
    {
        _ = ct;
        const string body =
            """{"detail":[{"loc":["questions","q1","criteria","c1"],"msg":"bad choice","type":"value_error"},{"loc":["questions","q2","criteria","1"],"msg":"bad level","type":"value_error"},{"loc":["questions","q2"],"msg":"bad question","type":"value_error"},{"loc":["state","x"],"msg":"bad state","type":"value_error"}]}""";
        ProxyError error = Normalize(400, body);
        using JsonDocument document = ErrorJson(error);
        JsonElement root = document.RootElement.GetProperty("error");
        string[] paths = root.GetProperty("details").EnumerateArray()
            .Select(static item => item.GetProperty("path").GetString()!).ToArray();
        await Assert.That(paths.SequenceEqual(
            ["questions[1].choices[1]", "questions[2].levels[1]", "questions[2]", "body"])).IsTrue();
        await Assert.That(error.Param).IsEqualTo("questions[1].choices[1]");
        await Assert.That(root.GetProperty("code").GetString()).IsEqualTo("upstream_validation_error");
    }

    [Test]
    public async Task ArrayDetailCapped20(CancellationToken ct)
    {
        _ = ct;
        var items = new StringBuilder();
        for (int index = 0; index < 25; index++)
        {
            if (index > 0)
            {
                items.Append(',');
            }

            items.Append($$"""{"loc":["questions","q0"],"msg":"m{{index}}","type":"value_error"}""");
        }

        ProxyError error = Normalize(400, $$"""{"detail":[{{items}}]}""");
        using JsonDocument document = ErrorJson(error);
        JsonElement details = document.RootElement.GetProperty("error").GetProperty("details");
        await Assert.That(details.GetArrayLength()).IsEqualTo(20);
        await Assert.That(details[19].GetProperty("message").GetString()).IsEqualTo("m19");
    }

    [Test]
    public async Task ArrayDetailUnknownEvidenceFieldsDropped(CancellationToken ct)
    {
        _ = ct;
        const string body =
            """{"debug":"SECRET_DEBUG","detail":[{"loc":["questions","q0"],"msg":"visible","type":"value_error","input":"SECRET_INPUT","ctx":{"secret":"SECRET_CTX"},"evidence":{"x":"SECRET_EVIDENCE"},"url":"SECRET_URL"}]}""";
        ProxyError error = Normalize(400, body);
        string encoded = Encoding.UTF8.GetString(error.UpstreamBody!);
        await Assert.That(encoded.Contains("SECRET_", StringComparison.Ordinal)).IsFalse();
        using JsonDocument document = JsonDocument.Parse(encoded);
        JsonElement detail = document.RootElement.GetProperty("error").GetProperty("details")[0];
        string[] fields = detail.EnumerateObject().Select(static property => property.Name).ToArray();
        await Assert.That(fields.SequenceEqual(["path", "message", "code"])).IsTrue();
        await Assert.That(detail.GetProperty("code").GetString()).IsEqualTo("value_error");
    }

    [Test]
    public async Task ArrayDetailCodeAndFirstPathParam(CancellationToken ct)
    {
        _ = ct;
        const string body =
            """{"detail":[{"loc":["other"],"msg":"unmapped","type":"value_error"},{"loc":["questions","q0"],"msg":"mapped"}]}""";
        ProxyError error = Normalize(400, body);
        using JsonDocument document = ErrorJson(error);
        JsonElement root = document.RootElement.GetProperty("error");
        await Assert.That(root.GetProperty("param").GetString()).IsEqualTo("questions[0]");
        await Assert.That(root.GetProperty("code").GetString()).IsEqualTo("upstream_validation_error");
        JsonElement details = root.GetProperty("details");
        await Assert.That(details[0].GetProperty("path").GetString()).IsEqualTo("body");
        await Assert.That(details[0].GetProperty("code").GetString()).IsEqualTo("value_error");
        await Assert.That(details[1].TryGetProperty("code", out _)).IsFalse();
    }

    [Test]
    public async Task BodyOver64kBecomesFallback(CancellationToken ct)
    {
        _ = ct;
        string body = "{\"error\":{\"message\":\"" + new string('x', 64_001) + "\",\"param\":\"state\"}}";
        ProxyError error = Normalize(400, body, retryAfter: "9");
        await Assert.That(error.Message).IsEqualTo(Fallback);
        await Assert.That(error.Param).IsNull();
        await Assert.That(error.RetryAfter).IsEqualTo("9");
        using JsonDocument document = ErrorJson(error);
        JsonElement root = document.RootElement.GetProperty("error");
        await Assert.That(root.TryGetProperty("details", out _)).IsFalse();
        await Assert.That(root.TryGetProperty("param", out _)).IsFalse();
        await Assert.That(root.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
    }

    [Test]
    public async Task NonJsonBodyFallbackMessage(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = Normalize(503, "unexpected upstream text");
        await Assert.That(error.Message).IsEqualTo(Fallback);
        using JsonDocument document = ErrorJson(error);
        await Assert.That(document.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("server_error");
        await Assert.That(document.RootElement.GetProperty("error").TryGetProperty("details", out _)).IsFalse();
    }

    [Test]
    public async Task DetailObjectMessageBounded(CancellationToken ct)
    {
        _ = ct;
        string body = "{\"detail\":{\"message\":\"" + new string('y', 600) + "\"}}";
        ProxyError error = Normalize(400, body);
        await Assert.That(error.Message).IsEqualTo(new string('y', 500) + "…");
        await Assert.That(error.Details).IsNull();
    }

    [Test]
    public async Task RetryAfterOnlyHeaderPreserved(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = Normalize(429, """{"error":{"message":"slow"}}""", retryAfter: "7");
        await Assert.That(error.RetryAfter).IsEqualTo("7");
        await Assert.That(error.HttpStatus).IsEqualTo(429);
        ProxyError native = NormalizeNative(503, """{"message":"busy"}""", retryAfter: "5");
        await Assert.That(native.RetryAfter).IsEqualTo("5");
        using JsonDocument document = ErrorJson(native);
        await Assert.That(document.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("server_error");
    }

    [Test]
    public async Task NativePathMapperPreservesQuestionsState(CancellationToken ct)
    {
        _ = ct;
        ProxyError questionParam = NormalizeNative(
            400, """{"error":{"message":"bad","param":"questions.q0"}}""");
        await Assert.That(questionParam.Param).IsEqualTo("questions.q0");
        ProxyError stateParam = NormalizeNative(
            400, """{"error":{"message":"bad","param":"state.foo"}}""");
        await Assert.That(stateParam.Param).IsEqualTo("state.foo");
        ProxyError otherParam = NormalizeNative(
            400, """{"error":{"message":"bad","param":"other.x"}}""");
        await Assert.That(otherParam.Param).IsNull();
        ProxyError detailString = NormalizeNative(
            400, """{"detail":"bad request for question \"q0\""}""");
        await Assert.That(detailString.Param).IsEqualTo("questions.q0");
        await Assert.That(detailString.Message).IsEqualTo("bad request for question \"q0\"");
        ProxyError detailArray = NormalizeNative(
            400,
            """{"detail":[{"loc":["state","x"],"msg":"a","type":"value_error"},{"loc":["questions","q0","nested",1],"msg":"b","type":"value_error"}]}""");
        using JsonDocument document = ErrorJson(detailArray);
        string[] paths = document.RootElement.GetProperty("error").GetProperty("details").EnumerateArray()
            .Select(static item => item.GetProperty("path").GetString()!).ToArray();
        await Assert.That(paths.SequenceEqual(["state.x", "questions.q0.nested.1"])).IsTrue();
        string longLocation = string.Join(',', Enumerable.Repeat("\"s\"", 22));
        ProxyError tooLong = NormalizeNative(
            400, $$"""{"detail":[{"loc":["questions",{{longLocation}}],"msg":"a","type":"value_error"}]}""");
        using JsonDocument tooLongDocument = ErrorJson(tooLong);
        await Assert.That(tooLongDocument.RootElement.GetProperty("error").GetProperty("details")[0]
            .GetProperty("path").GetString()).IsEqualTo("body");
    }
}
