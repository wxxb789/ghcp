using System.Text;
using Ghcp.Features.SystemOne;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class SystemOneValidationTests
{
    private static SystemOneRequestValidator.ValidatedRequest Validate(string json) =>
        SystemOneRequestValidator.Validate(Encoding.UTF8.GetBytes(json), "application/json");

    private static ProxyError RequireError(string json)
    {
        try
        {
            _ = Validate(json);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected a validation error");
    }

    private static async Task AssertStateMessage(ProxyError error)
    {
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Param).IsEqualTo("systemone");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual<object>(["state"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("custom");
        await Assert.That(detail.Message)
            .IsEqualTo("Expected a string, object or array within the JSON size and depth limits");
    }

    [Test]
    public async Task MinimalStringStateAccepted(CancellationToken ct)
    {
        _ = ct;
        SystemOneRequestValidator.ValidatedRequest request = Validate(
            """{"model":"m","state":"hello","questions":{"q":{"type":"noul"}}}""");
        await Assert.That(request.Model).IsEqualTo("m");
        await Assert.That(request.QuestionKeys.SequenceEqual(["q"])).IsTrue();
    }

    [Test]
    public async Task ArrayAndObjectStateAccepted(CancellationToken ct)
    {
        _ = ct;
        _ = Validate("""{"model":"m","state":[1,"two",true,null,{"a":[2]}],"questions":{"q":{"type":"noul"}}}""");
        _ = Validate("""{"model":"m","state":{"a":[1,2],"b":{"c":"d"}},"questions":{"q":{"type":"noul"}}}""");
    }

    [Test]
    public async Task NoulCriteriaBooleansAccepted(CancellationToken ct)
    {
        _ = ct;
        _ = Validate("""{"model":"m","state":"s","questions":{"q":{"type":"noul","criteria":{"true":"yes","false":"no"}}}}""");
        _ = Validate("""{"model":"m","state":"s","questions":{"q":{"type":"noul","criteria":null}}}""");
        _ = Validate("""{"model":"m","state":"s","questions":{"q":{"type":"noul","criteria":{}}}}""");
    }

    [Test]
    public async Task ChoiceCriteriaNullAndStringAccepted(CancellationToken ct)
    {
        _ = ct;
        _ = Validate("""{"model":"m","state":"s","questions":{"arbitrary key":{"type":"choice","criteria":{"first":"a","second":null}}}}""");
    }

    [Test]
    public async Task ScoreCriteriaStringsAccepted(CancellationToken ct)
    {
        _ = ct;
        _ = Validate("""{"model":"m","state":"s","questions":{"q":{"type":"score","criteria":["low","high"]}}}""");
    }

    [Test]
    public async Task InstructionsOptionalAccepted(CancellationToken ct)
    {
        _ = ct;
        _ = Validate("""{"model":"m","state":"s","questions":{"q":{"type":"noul"}}}""");
        _ = Validate("""{"model":"m","state":"s","questions":{"q":{"type":"noul","instructions":"be careful"}}}""");
        _ = Validate("""{"model":"m","state":"s","questions":{"q":{"type":"choice","criteria":{"a":null}},"s":{"type":"score","criteria":["x"]}}}""");
    }

    [Test]
    public async Task UnknownFieldRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError(
            """{"model":"m","state":"s","questions":{"q":{"type":"noul"}},"extra":true}""");
        await Assert.That(error.Message).IsEqualTo("Invalid request payload");
        await Assert.That(error.Param).IsEqualTo("systemone");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path).IsEmpty();
        await Assert.That(detail.Code).IsEqualTo("unrecognized_keys");
        await Assert.That(detail.Message).IsEqualTo("Unrecognized key: \"extra\"");
        ProxyError nested = RequireError(
            """{"model":"m","state":"s","questions":{"q":{"type":"noul","extra":1}}}""");
        await Assert.That(nested.Details!.Single().Path.SequenceEqual<object>(["questions", "q"])).IsTrue();
    }

    [Test]
    public async Task EmptyOrTooManyQuestionsRejected(CancellationToken ct)
    {
        _ = ct;
        foreach (string json in new[]
                 {
                     """{"model":"m","state":"s","questions":{}}""",
                     TooManyQuestionsJson(),
                 })
        {
            ProxyError error = RequireError(json);
            ProxyErrorDetail detail = error.Details!.Single();
            await Assert.That(detail.Path.SequenceEqual<object>(["questions"])).IsTrue();
            await Assert.That(detail.Code).IsEqualTo("custom");
            await Assert.That(detail.Message).IsEqualTo("Expected between 1 and 255 questions");
        }
    }

    [Test]
    public async Task QuestionTypeUnknownRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"model":"m","state":"s","questions":{"q":{"type":"box"}}}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual<object>(["questions", "q", "type"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("invalid_union");
        await Assert.That(detail.Message).IsEqualTo("Invalid discriminator value. Expected 'noul' | 'choice' | 'score'");
    }

    [Test]
    public async Task StateValueLimitAndDepthRejected(CancellationToken ct)
    {
        _ = ct;
        var values = new StringBuilder("[");
        for (int index = 0; index < 10_001; index++)
        {
            if (index > 0)
            {
                values.Append(',');
            }

            values.Append('1');
        }

        values.Append(']');
        await AssertStateMessage(RequireError(
            "{\"model\":\"m\",\"state\":" + values + ",\"questions\":{\"q\":{\"type\":\"noul\"}}}"));
        string deep = new string('[', 33) + new string(']', 33);
        await AssertStateMessage(RequireError(
            "{\"model\":\"m\",\"state\":" + deep + ",\"questions\":{\"q\":{\"type\":\"noul\"}}}"));
    }

    [Test]
    public async Task ChoiceCriteriaEmptyOrArrayRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError empty = RequireError(
            """{"model":"m","state":"s","questions":{"q":{"type":"choice","criteria":{}}}}""");
        ProxyErrorDetail emptyDetail = empty.Details!.Single();
        await Assert.That(emptyDetail.Path.SequenceEqual<object>(["questions", "q", "criteria"])).IsTrue();
        await Assert.That(emptyDetail.Message).IsEqualTo("Expected at least one choice with a string or null criterion");
        ProxyError array = RequireError(
            """{"model":"m","state":"s","questions":{"q":{"type":"choice","criteria":["a"]}}}""");
        await Assert.That(array.Details!.Single().Message).IsEqualTo("Expected a plain JSON object");
        ProxyError value = RequireError(
            """{"model":"m","state":"s","questions":{"q":{"type":"choice","criteria":{"a":1}}}}""");
        await Assert.That(value.Details!.Single().Message)
            .IsEqualTo("Expected at least one choice with a string or null criterion");
    }

    [Test]
    public async Task StateNonPlainAndLongStringRejected(CancellationToken ct)
    {
        _ = ct;
        await AssertStateMessage(RequireError(
            """{"model":"m","state":5,"questions":{"q":{"type":"noul"}}}"""));
        string longString = new('a', 10_485_761);
        await AssertStateMessage(RequireError(
            "{\"model\":\"m\",\"state\":\"" + longString + "\",\"questions\":{\"q\":{\"type\":\"noul\"}}}"));
    }

    private static string TooManyQuestionsJson()
    {
        var questions = new StringBuilder();
        for (int index = 0; index < 256; index++)
        {
            if (index > 0)
            {
                questions.Append(',');
            }

            questions.Append($"\"q{index}\":{{\"type\":\"noul\"}}");
        }

        return $"{{\"model\":\"m\",\"state\":\"s\",\"questions\":{{{questions}}}}}";
    }
}
