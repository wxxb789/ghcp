using System.Text;
using System.Text.Json;
using Ghcp.Features.Embeddings;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class EmbeddingsValidationTests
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
        JsonDocument.Parse(File.ReadAllBytes(EmbeddingsImageEvidence.FilePath(
            EmbeddingsImageEvidence.EmbeddingsFixtures + "/validation.json")));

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
            EmbeddingsRequest request = EmbeddingsRequestValidator.Validate(body, "application/json");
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

    private static ProxyError? CaptureError(byte[] body, string? contentType)
    {
        try
        {
            _ = EmbeddingsRequestValidator.Validate(body, contentType);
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

    [Test]
    public async Task MissingModelRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"input":"x"}""");
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Message).IsEqualTo("Invalid request payload");
        await Assert.That(error.Param).IsEqualTo("openai.embeddings");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual(["model"])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("invalid_type");
        await Assert.That(detail.Message).IsEqualTo("Invalid input: expected string, received undefined");
        await Assert.That(detail.Expected).IsEqualTo("string");
    }

    [Test]
    public async Task EmptyModelRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"input":"x","model":""}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("too_small");
        await Assert.That(detail.Message).IsEqualTo("Too small: expected string to have >=1 characters");
    }

    [Test]
    public async Task NegativeDimensionsRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"input":"x","model":"m","dimensions":-1}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("too_small");
        await Assert.That(detail.Message).IsEqualTo("Too small: expected number to be >=0");
    }

    [Test]
    public async Task FractionalDimensionsRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"input":"x","model":"m","dimensions":1.5}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("invalid_type");
        await Assert.That(detail.Message).IsEqualTo("Invalid input: expected int, received number");
        await Assert.That(detail.Expected).IsEqualTo("int");
    }

    [Test]
    public async Task EncodingFormatInvalidRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"input":"x","model":"m","encoding_format":"xml"}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("invalid_value");
        await Assert.That(detail.Message).IsEqualTo("Invalid option: expected one of \"float\"|\"base64\"");
    }

    [Test]
    public async Task UserEmptyRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"input":"x","model":"m","user":""}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("too_small");
        await Assert.That(detail.Message).IsEqualTo("Too small: expected string to have >=1 characters");
    }

    [Test]
    public async Task InputArrayNonStringRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireError("""{"input":["ok",1],"model":"m"}""");
        await Assert.That(error.Details!.Count).IsEqualTo(2);
        await Assert.That(error.Details![0].Path.SequenceEqual(["input"])).IsTrue();
        await Assert.That(error.Details![0].Message).IsEqualTo("Invalid input: expected string, received array");
        await Assert.That(error.Details![1].Path.SequenceEqual(["input", 1])).IsTrue();
        await Assert.That(error.Details![1].Message).IsEqualTo("Invalid input: expected string, received number");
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
        ProxyError missingContentType = CaptureError("""{"input":"x","model":"m"}"""u8.ToArray(), null)!;
        await Assert.That(missingContentType.HttpStatus).IsEqualTo(400);
        await Assert.That(missingContentType.Details![0].Message)
            .IsEqualTo("Invalid input: expected object, received undefined");
    }
}
