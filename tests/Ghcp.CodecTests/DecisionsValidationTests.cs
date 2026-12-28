using System.Text;
using System.Text.Json;
using Ghcp.Features.Decisions;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsValidationTests
{
    public static IEnumerable<string> CaseNames()
    {
        using JsonDocument document = ReadFixture();
        foreach (JsonElement item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            yield return item.GetProperty("name").GetString()!;
        }
    }

    private static JsonDocument ReadFixture() =>
        JsonDocument.Parse(File.ReadAllBytes(DecisionsEvidence.FilePath(
            DecisionsEvidence.DecisionsFixtures + "/validation.json")));

    [Test, MethodDataSource(nameof(CaseNames))]
    public async Task RequestCaseMatchesReference(string caseName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using JsonDocument fixture = ReadFixture();
        JsonElement row = fixture.RootElement.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == caseName);
        JsonElement input = row.GetProperty("input");
        JsonElement expected = row.GetProperty("expected");
        byte[] body = Encoding.UTF8.GetBytes(input.GetRawText());

        if (expected.GetProperty("valid").GetBoolean())
        {
            Ghcp.Kernel.Decisions.DecisionRequest request =
                DecisionsRequestValidator.Validate(body, "application/json");
            await Assert.That(request.Model).IsEqualTo(input.GetProperty("model").GetString());
            return;
        }

        ProxyError? error = CaptureError(body, "application/json");
        await Assert.That(error).IsNotNull().Because(caseName);
        await Assert.That(error!.HttpStatus).IsEqualTo(expected.GetProperty("status").GetInt32());
        using JsonDocument actual = JsonDocument.Parse(OpenAiErrorEncoder.Encode(error));
        using JsonDocument expectedBody = JsonDocument.Parse(expected.GetProperty("body").GetRawText());
        await Assert.That(JsonElement.DeepEquals(actual.RootElement, expectedBody.RootElement)).IsTrue()
            .Because($"{caseName}: {Encoding.UTF8.GetString(OpenAiErrorEncoder.Encode(error))}");
    }

    [Test]
    public async Task UnknownFieldRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError(
            """{"model":"m","input":"x","questions":[{"type":"predicate","instructions":"q"}],"extra":true}""");
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Message).IsEqualTo("Invalid request payload");
        await Assert.That(error.Param).IsEqualTo("openai.decisions");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path).IsEmpty();
        await Assert.That(detail.Code).IsEqualTo("unrecognized_keys");
        await Assert.That(detail.Message).IsEqualTo("Unrecognized key: \"extra\"");
    }

    [Test]
    public async Task InputJsonDepthRejected(CancellationToken ct)
    {
        _ = ct;
        var data = new StringBuilder();
        for (int index = 0; index < 32; index++)
        {
            data.Append("{\"a\":");
        }

        data.Append('1');
        data.Append('}', 32);
        string body =
            $$"""{"model":"m","input":"x","questions":[{"type":"predicate","instructions":[{"type":"input_json","data":{{data}}}]}]}""";
        ProxyError error = RequireError(body);
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual<object>(["questions", 0, "instructions", 0, "data"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("custom");
        await Assert.That(detail.Message).IsEqualTo("input_json.data exceeds 32 container levels");
    }

    [Test]
    public async Task ChoiceQuestionNeedsTwoChoices(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError(
            """{"model":"m","input":"x","questions":[{"type":"choice","instructions":"q","choices":[{"value":"a"}]}]}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual<object>(["questions", 0, "choices"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("too_small");
        await Assert.That(detail.Message).IsEqualTo("Too small: expected array to have >=2 items");
    }

    [Test]
    public async Task QuestionCountAbove400Rejected(CancellationToken ct)
    {
        _ = ct;
        var questions = new StringBuilder();
        for (int index = 0; index < 401; index++)
        {
            if (index > 0)
            {
                questions.Append(',');
            }

            questions.Append("{\"type\":\"predicate\",\"instructions\":\"q\"}");
        }

        ProxyError error = RequireError($"{{\"model\":\"m\",\"input\":\"x\",\"questions\":[{questions}]}}");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual<object>(["questions"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("too_big");
        await Assert.That(detail.Message).IsEqualTo("Too big: expected array to have <=400 items");
    }

    [Test]
    public async Task PromptCacheOptionsStrictRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError(
            """{"model":"m","input":"x","questions":[{"type":"predicate","instructions":"q"}],"prompt_cache_options":{"mode":"explicit","extra":1}}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual<object>(["prompt_cache_options"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("unrecognized_keys");
        await Assert.That(detail.Message).IsEqualTo("Unrecognized key: \"extra\"");
    }

    [Test]
    public async Task SafetyIdentifierTooLongRejected(CancellationToken ct)
    {
        _ = ct;
        string body =
            $$"""{"model":"m","input":"x","questions":[{"type":"predicate","instructions":"q"}],"safety_identifier":"{{new string('a', 129)}}"}""";
        ProxyError error = RequireError(body);
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual<object>(["safety_identifier"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("too_big");
        await Assert.That(detail.Message).IsEqualTo("Too big: expected string to have <=128 characters");
    }

    [Test]
    public async Task DuplicateKeysRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError? error = CaptureError(
            """{"model":"m","model":"n","input":"x","questions":[{"type":"predicate","instructions":"q"}]}"""u8.ToArray(),
            "application/json");
        await Assert.That(error).IsNotNull();
        await Assert.That(error!.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Message).IsEqualTo("Bad Request");
        await Assert.That(Encoding.UTF8.GetString(OpenAiErrorEncoder.Encode(error)))
            .IsEqualTo("""{"error":{"message":"Bad Request","type":"invalid_request_error"}}""");
    }

    [Test]
    public async Task NonObjectRootRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("[]");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path).IsEmpty();
        await Assert.That(detail.Code).IsEqualTo("invalid_type");
        await Assert.That(detail.Message).IsEqualTo("Invalid input: expected object, received array");
        await Assert.That(detail.Expected).IsEqualTo("object");
        ProxyError missingContentType = CaptureError("""{"model":"m","input":"x","questions":[]}"""u8.ToArray(), null)!;
        await Assert.That(missingContentType.HttpStatus).IsEqualTo(400);
        await Assert.That(missingContentType.Details![0].Message)
            .IsEqualTo("Invalid input: expected object, received undefined");
    }

    private static ProxyError? CaptureError(byte[] body, string? contentType)
    {
        try
        {
            _ = DecisionsRequestValidator.Validate(body, contentType);
            return null;
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }
    }

    private static ProxyError RequireError(string json) =>
        CaptureError(Encoding.UTF8.GetBytes(json), "application/json")
        ?? throw new InvalidOperationException("expected a validation error");
}
