using System.Text;
using System.Text.Json;
using Ghcp.Features.ImagesGenerations;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ImagesValidationTests
{
    public static IEnumerable<string> CaseNames()
    {
        foreach (string root in new[] { EmbeddingsImageEvidence.GenerationsFixtures, EmbeddingsImageEvidence.EditsFixtures })
        {
            string kind = root == EmbeddingsImageEvidence.GenerationsFixtures ? "generation" : "edit";
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(EmbeddingsImageEvidence.FilePath(root + "/validation.json")));
            foreach (JsonElement item in document.RootElement.GetProperty("cases").EnumerateArray())
            {
                yield return kind + ":" + item.GetProperty("name").GetString()!;
            }
        }
    }

    [Test, MethodDataSource(nameof(CaseNames))]
    public async Task RequestCaseMatchesReference(string caseName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string[] parts = caseName.Split(':', 2);
        string root = parts[0] == "generation"
            ? EmbeddingsImageEvidence.GenerationsFixtures
            : EmbeddingsImageEvidence.EditsFixtures;
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllBytes(EmbeddingsImageEvidence.FilePath(root + "/validation.json")));
        JsonElement row = fixture.RootElement.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == parts[1]);
        JsonElement input = row.GetProperty("input");
        JsonElement expected = row.GetProperty("expected");
        byte[] body = Encoding.UTF8.GetBytes(input.GetRawText());
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);

        if (expected.GetProperty("valid").GetBoolean())
        {
            if (parts[0] == "generation")
            {
                ImageGenerationRequest request = ImagesRequestValidator.ValidateGeneration(parsed);
                await Assert.That(request.Model).IsEqualTo(input.GetProperty("model").GetString());
            }
            else
            {
                ImageEditRequest request = ImagesRequestValidator.ValidateEdit(parsed);
                await Assert.That(request.Prompt).IsEqualTo(input.GetProperty("prompt").GetString());
            }

            return;
        }

        ProxyError? error = CaptureError(parts[0] == "generation", parsed);
        await Assert.That(error).IsNotNull().Because(caseName);
        await Assert.That(error!.HttpStatus).IsEqualTo(expected.GetProperty("status").GetInt32());
        using JsonDocument actual = JsonDocument.Parse(OpenAiErrorEncoder.Encode(error));
        using JsonDocument expectedBody = JsonDocument.Parse(expected.GetProperty("body").GetRawText());
        await Assert.That(JsonElement.DeepEquals(actual.RootElement, expectedBody.RootElement)).IsTrue()
            .Because($"{caseName}: {Encoding.UTF8.GetString(OpenAiErrorEncoder.Encode(error))}");
    }

    private static ProxyError? CaptureError(bool generation, JsonRewriteParseResult parsed)
    {
        try
        {
            if (generation)
            {
                _ = ImagesRequestValidator.ValidateGeneration(parsed);
            }
            else
            {
                _ = ImagesRequestValidator.ValidateEdit(parsed);
            }

            return null;
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }
    }

    private static ProxyError RequireEditError(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);
        return CaptureError(generation: false, parsed)
            ?? throw new InvalidOperationException("expected a validation error");
    }

    [Test]
    public async Task BothImageReferencesRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireEditError(
            """{"prompt":"p","images":[{"image_url":"https://example.test/a.png","file_id":"file-1"}]}""");
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Message).IsEqualTo("Invalid request payload");
        await Assert.That(error.Param).IsEqualTo("openai.images.edits");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual(["images", 0])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("custom");
        await Assert.That(detail.Message).IsEqualTo("Provide exactly one of image_url or file_id.");
    }

    [Test]
    public async Task NeitherImageReferenceRejected(CancellationToken ct)
    {
        _ = ct;
        ProxyError error = RequireEditError("""{"prompt":"p","images":[{}]}""");
        ProxyErrorDetail detail = error.Details!.Single();
        await Assert.That(detail.Path.SequenceEqual(["images", 0])).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("custom");
        await Assert.That(detail.Message).IsEqualTo("Provide exactly one of image_url or file_id.");
    }
}
