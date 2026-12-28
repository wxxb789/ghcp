using System.Text;
using Ghcp.Features.SystemOne;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class SystemOneResponseTests
{
    private static ReadOnlyMemory<byte> Validate(string json, params string[] keys) =>
        SystemOneResponseValidator.Validate(Encoding.UTF8.GetBytes(json), keys);

    private static ProxyError RequireError(string json, params string[] keys)
    {
        try
        {
            _ = Validate(json, keys);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected a System One response error");
    }

    private static async Task AssertError(ProxyError error, string message)
    {
        await Assert.That(error.HttpStatus).IsEqualTo(502);
        await Assert.That(error.Kind).IsEqualTo(ProxyErrorKind.TranslationFailure);
        await Assert.That(error.Code).IsEqualTo("invalid_upstream_systemone_response");
        await Assert.That(error.Message).IsEqualTo(message);
    }

    [Test]
    public async Task ValidResponsePreservesUnknownRaw(CancellationToken ct)
    {
        _ = ct;
        const string json =
            """{ "model" : "m", "answers": {"q0": {"type":"noul","noul":0.5,"extra":1.0}}, "usage": {"input_tokens":1,"output_tokens":2,"other":true}, "unknown":"x" }""";
        ReadOnlyMemory<byte> result = Validate(json, "q0");
        await Assert.That(Encoding.UTF8.GetString(result.Span)).IsEqualTo(json);
    }

    [Test]
    public async Task MissingAnswerRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError(
            """{"model":"m","answers":{"q0":{"type":"noul","noul":0.5}},"usage":{"input_tokens":1,"output_tokens":2}}""",
            "q0", "q1");
        await AssertError(error, "Upstream System One response has missing or extra answers.");
    }

    [Test]
    public async Task ExtraAnswerRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError(
            """{"model":"m","answers":{"q0":{"type":"noul","noul":0.5},"extra":{"type":"refusal"}},"usage":{"input_tokens":1,"output_tokens":2}}""",
            "q0");
        await AssertError(error, "Upstream System One response has missing or extra answers.");
    }

    [Test]
    public async Task InvalidAnswerShapeRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError shape = RequireError(
            """{"model":"m","answers":{"q0":{"type":"refusal"}}}""", "q0");
        await AssertError(shape, "Upstream System One response has an invalid shape.");
        ProxyError answer = RequireError(
            """{"model":"m","answers":{"q0":{"type":"noul"}},"usage":{"input_tokens":1,"output_tokens":2}}""", "q0");
        await AssertError(answer, "Upstream System One response has an invalid answer.");
        ProxyError unknown = RequireError(
            """{"model":"m","answers":{"q0":{"type":"unknown"}},"usage":{"input_tokens":1,"output_tokens":2}}""", "q0");
        await AssertError(unknown, "Upstream System One response has an invalid answer.");
    }

    [Test]
    public async Task InvertedBoxRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError(
            """{"model":"m","answers":{"q0":{"type":"box","box":{"top":10,"bottom":5,"left":0,"right":1},"confidence":null}},"usage":{"input_tokens":1,"output_tokens":2}}""",
            "q0");
        await AssertError(error, "Upstream System One response has an invalid answer.");
        ProxyError leftRight = RequireError(
            """{"model":"m","answers":{"q0":{"type":"box","box":{"top":0,"bottom":1,"left":2,"right":1},"confidence":0.5}},"usage":{"input_tokens":1,"output_tokens":2}}""",
            "q0");
        await AssertError(leftRight, "Upstream System One response has an invalid answer.");
    }

    [Test]
    public async Task ProbabilityOrConfidenceOutOfRangeRejected(CancellationToken ct)
    {
        _ = ct;
        foreach (string answer in new[]
                 {
                     """{"type":"noul","noul":1.1}""",
                     """{"type":"choice","choice":"a","confidence":-0.1,"probabilities":{"a":0.5}}""",
                     """{"type":"choice","choice":"a","confidence":0.5,"probabilities":{"a":1.2}}""",
                     """{"type":"score","score":1,"confidence":0.5,"legend":{},"probabilities":{"0":1.5}}""",
                 })
        {
            ProxyError error = RequireError(
                "{\"model\":\"m\",\"answers\":{\"q0\":" + answer +
                "},\"usage\":{\"input_tokens\":1,\"output_tokens\":2}}",
                "q0");
            await AssertError(error, "Upstream System One response has an invalid answer.");
        }
    }
}
