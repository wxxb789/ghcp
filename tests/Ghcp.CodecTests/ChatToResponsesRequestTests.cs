using System.Text;
using System.Text.Json;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class ChatToResponsesRequestTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ChatToResponses", "*.request.json", "*.cases.json");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ChatToResponses");
        string basePath = Path.Combine(directory, caseName);
        JsonElement meta = CrossWireFixture.Meta(basePath + ".meta.json");
        string casesPath = basePath + ".cases.json";
        if (File.Exists(casesPath))
        {
            using JsonDocument cases = FixtureJson.ReadDocument(casesPath);
            foreach (JsonElement subcase in cases.RootElement.EnumerateArray())
            {
                string name = subcase.TryGetProperty("name", out JsonElement subName)
                    ? subName.GetString()!
                    : caseName;
                byte[] requestBody = Encoding.UTF8.GetBytes(subcase.GetProperty("request").GetRawText());
                CrossWireRequestRun run = await CrossWireFixture.RunChatToResponsesRequestAsync(requestBody, meta, ct);
                await AssertSubcaseAsync(caseName + "/" + name, run, subcase, ct);
            }

            return;
        }

        byte[] body = await File.ReadAllBytesAsync(basePath + ".request.json", ct);
        CrossWireRequestRun result = await CrossWireFixture.RunChatToResponsesRequestAsync(body, meta, ct);
        await AssertSubcaseAsync(caseName, result, null, ct, basePath);
        if (caseName == "response-format-json-schema")
        {
            await AssertResponseFormatPoliciesAsync(meta, ct);
        }
    }

    private static async Task AssertResponseFormatPoliciesAsync(JsonElement meta, CancellationToken ct)
    {
        const string prefix =
            """{"model":"mock-responses-only","messages":[{"role":"user","content":"hello"}],"response_format":""";
        foreach (string translated in new[]
        {
            """{"type":"text"}""",
            """{"type":"json_object"}""",
            """{"type":"json_schema","json_schema":{"name":"out","schema":{"type":"object"}}}""",
        })
        {
            byte[] request = Encoding.UTF8.GetBytes(prefix + translated + "}");
            OpenAiChatValidationResult validation = OpenAiChatRequestValidator.ValidateTranslated(request, "application/json");
            await Assert.That(validation.Error).IsNull().Because("translated validation: " + translated);
            CrossWireRequestRun translatedRun = await CrossWireFixture.RunChatToResponsesRequestAsync(request, meta, ct);
            await Assert.That(translatedRun.Error).IsNull().Because("translated request: " + translated);
            JsonElement root = CrossWireFixture.Parse(Encoding.UTF8.GetString(translatedRun.Body!));
            if (translated.Contains("\"type\":\"text\"", StringComparison.Ordinal))
            {
                await Assert.That(root.TryGetProperty("text", out _)).IsFalse()
                    .Because("text response_format maps to the default text format");
            }
            else
            {
                await Assert.That(root.GetProperty("text").GetProperty("format").GetProperty("type").GetString())
                    .IsEqualTo(translated.Contains("json_object", StringComparison.Ordinal) ? "json_object" : "json_schema");
            }
        }

        byte[] passthrough = Encoding.UTF8.GetBytes(
            prefix + """{"type":"json_schema","json_schema":{"name":"out","schema":{"type":"object"}}}""" + "}");
        OpenAiChatValidationResult strict = OpenAiChatRequestValidator.Validate(passthrough, "application/json");
        await Assert.That(strict.Error).IsNotNull();
        IReadOnlyList<object> strictPath = strict.Error!.Details![0].Path;
        await Assert.That(strictPath.Count).IsEqualTo(2);
        await Assert.That(strictPath[0]).IsEqualTo("response_format");
        await Assert.That(strictPath[1]).IsEqualTo("type");
        await Assert.That(strict.Error.Details[0].Message).IsEqualTo("Invalid input: expected \"json_object\"");

        byte[] invalid = Encoding.UTF8.GetBytes(prefix + """{"type":"json_schema","json_schema":{"name":"out"}}""" + "}");
        CrossWireRequestRun invalidRun = await CrossWireFixture.RunChatToResponsesRequestAsync(invalid, meta, ct);
        await Assert.That(invalidRun.Error).IsNotNull();
        await Assert.That(invalidRun.Error!.Details is { Count: > 0 }).IsTrue();
        await Assert.That(invalidRun.Error.Details!.Any(static detail =>
            detail.Path.Any(static segment => segment is string text && text == "json_schema")
            && detail.Message.Contains("json_schema", StringComparison.Ordinal))).IsTrue()
            .Because("invalid json_schema error must name json_schema");
        await Assert.That(invalidRun.Error.Details!.Any(static detail => detail.Message.Contains("json_object", StringComparison.Ordinal)))
            .IsFalse().Because("translated invalid json_schema must not blame json_object");

        byte[] extra = Encoding.UTF8.GetBytes(
            prefix + """{"type":"json_object","json_schema":{"name":"out","schema":{"type":"object"}}}""" + "}");
        CrossWireRequestRun extraRun = await CrossWireFixture.RunChatToResponsesRequestAsync(extra, meta, ct);
        await Assert.That(extraRun.Error).IsNull();
        await Assert.That(extraRun.Effects.Count(static effect =>
            effect == "lossy_field_ignored:response_format.json_schema")).IsEqualTo(1)
            .Because("json_object with extra json_schema must be counted once");
    }

    private static async Task AssertSubcaseAsync(
        string caseName,
        CrossWireRequestRun run,
        JsonElement? subcase,
        CancellationToken ct,
        string? basePath = null)
    {
        string? errorPath = basePath is null ? null : basePath + ".error.json";
        bool expectsError = subcase?.TryGetProperty("error", out JsonElement inlineError) == true
            || (basePath is not null && File.Exists(errorPath));
        if (expectsError)
        {
            await Assert.That(run.Error).IsNotNull().Because(caseName + ": expected rejection");
            JsonElement expected = subcase?.GetProperty("error") ?? CrossWireFixture.Meta(errorPath!);
            await CrossWireFixture.AssertErrorAsync(caseName, run.Error!, expected);
            return;
        }

        await Assert.That(run.Error).IsNull()
            .Because(caseName + (run.Error is null ? string.Empty : ": " + run.Error.Message));
        if (subcase?.TryGetProperty("expected", out JsonElement inlineExpected) == true)
        {
            await CrossWireFixture.AssertCanonicalJsonAsync(caseName, Encoding.UTF8.GetString(run.Body!), inlineExpected);
        }
        else if (basePath is not null)
        {
            await CrossWireFixture.AssertCanonicalJsonAsync(
                caseName,
                Encoding.UTF8.GetString(run.Body!),
                basePath + ".expected.responses.json",
                ct);
        }

        if (subcase?.TryGetProperty("effects", out JsonElement inlineEffects) == true)
        {
            await CrossWireFixture.AssertEffectsJsonAsync(caseName, run.Effects, inlineEffects);
        }
        else if (basePath is not null)
        {
            await CrossWireFixture.AssertEffectsAsync(caseName, basePath + ".effects.json", run.Effects, ct);
        }
    }
}
