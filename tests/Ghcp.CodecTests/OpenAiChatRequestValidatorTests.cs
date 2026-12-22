using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class OpenAiChatRequestValidatorTests
{
    private static readonly HashSet<string> StatusChangingRootReplaceIds =
    [
        "chat-validation-current-fields",
        "chat-duplicate-keys",
        "chat-invalid-utf8",
        "legacy-upgrade",
    ];

    public static IEnumerable<string> InvalidCaseNames()
    {
        string directory = FixtureJson.FixtureDirectory("OpenAiChatProtocol", "invalid");
        foreach (string path in Directory.GetFiles(directory, "*.meta.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".meta.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(InvalidCaseNames)), Timeout(10_000)]
    public async Task InvalidFixtureMatchesOracle(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("OpenAiChatProtocol", "invalid");
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        JsonElement metaRoot = meta.RootElement;
        string? contentType = metaRoot.GetProperty("contentType").ValueKind == JsonValueKind.Null
            ? null
            : metaRoot.GetProperty("contentType").GetString();
        string kind = metaRoot.GetProperty("kind").GetString()!;
        string expectedText = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".error.json"), ct);
        using JsonDocument expectedDocument = JsonDocument.Parse(expectedText);
        JsonElement expectedBody = expectedDocument.RootElement;

        OpenAiChatValidationResult result = OpenAiChatRequestValidator.Validate(body, contentType);

        await Assert.That(result.Error is not null).IsTrue().Because($"{caseName}: expected an error");
        ProxyError error = result.Error!;
        await Assert.That(error.HttpStatus).IsEqualTo(metaRoot.GetProperty("expectedStatus").GetInt32());
        JsonElement expectedError = expectedBody.GetProperty("error");
        await Assert.That(error.Message).IsEqualTo(expectedError.GetProperty("message").GetString()!);
        await Assert.That(OpenAiErrorEncoder.LocalErrorType(error.HttpStatus)).IsEqualTo(expectedError.GetProperty("type").GetString()!);

        if (kind == "bad-request")
        {
            byte[] encoded = ProxyErrorBody.Encode(error, OpenAiErrorEncoder.LocalErrorType(error.HttpStatus));
            string actual = Encoding.UTF8.GetString(encoded);
            await Assert.That(actual).IsEqualTo(expectedText.TrimEnd('\n'));
            await Assert.That(actual).IsEqualTo("""{"error":{"message":"Bad Request","type":"invalid_request_error"}}""");
        }
        else
        {
            await Assert.That(error.Param).IsEqualTo(expectedError.GetProperty("param").GetString());
            JsonElement expectedDetails = expectedError.GetProperty("details");
            IReadOnlyList<ProxyErrorDetail>? actualDetails = error.Details;
            await Assert.That(actualDetails is not null).IsTrue().Because(caseName);
            await Assert.That(actualDetails!.Count).IsEqualTo(expectedDetails.GetArrayLength()).Because(caseName + " details");
            for (int index = 0; index < expectedDetails.GetArrayLength(); index++)
            {
                JsonElement expectedDetail = expectedDetails[index];
                ProxyErrorDetail actualDetail = actualDetails[index];
                await Assert.That(actualDetail.Code).IsEqualTo(expectedDetail.GetProperty("code").GetString()).Because($"{caseName} detail {index}");
                await AssertPathAsync(actualDetail.Path, expectedDetail.GetProperty("path"));
                if (actualDetail.Code == "custom")
                {
                    await Assert.That(actualDetail.Message).IsEqualTo(expectedDetail.GetProperty("message").GetString()).Because($"{caseName} detail {index} custom message");
                }
            }
        }

        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".oracle.json"));
        int oracleStatus = metaRoot.GetProperty("oracleStatus").GetInt32();
        int expectedStatus = metaRoot.GetProperty("expectedStatus").GetInt32();
        int statusImpliedByBody = oracle.RootElement switch
        {
            { ValueKind: JsonValueKind.Object } value when value.TryGetProperty("error", out JsonElement envelope)
                && envelope.ValueKind == JsonValueKind.Object && envelope.GetProperty("type").GetString() == "invalid_request_error" => 400,
            { ValueKind: JsonValueKind.Object } value when value.TryGetProperty("model", out JsonElement model)
                && model.ValueKind == JsonValueKind.String && value.TryGetProperty("messages", out JsonElement messages)
                && messages.ValueKind == JsonValueKind.Array => 200,
            _ => 0,
        };
        await Assert.That(oracleStatus).IsEqualTo(statusImpliedByBody).Because(caseName + " oracle status");

        foreach (JsonElement delta in metaRoot.GetProperty("deltas").EnumerateArray())
        {
            string id = delta.GetProperty("id").GetString()!;
            await Assert.That(DeltaIds.ChatValidator.Contains(id)).IsTrue().Because(caseName + " delta " + id);
            foreach (JsonElement patch in delta.GetProperty("patch").EnumerateArray())
            {
                if (patch.GetProperty("path").GetString() == string.Empty)
                {
                    await Assert.That(oracleStatus != expectedStatus && StatusChangingRootReplaceIds.Contains(id))
                        .IsTrue().Because(caseName + " whole-document patch for " + id);
                }
            }
        }

        JsonElement patched = FixtureJson.ApplyDeltaPatches(oracle.RootElement, metaRoot.GetProperty("deltas"));
        using JsonDocument expectedAgain = JsonDocument.Parse(expectedText);
        await Assert.That(FixtureJson.CanonicalEqual(patched, expectedAgain.RootElement))
            .IsTrue()
            .Because($"{caseName}: oracle patch {FixtureJson.CanonicalText(patched)} expected {FixtureJson.CanonicalText(expectedAgain.RootElement)}");
    }

    [Test, Timeout(10_000)]
    public async Task InvalidUtf8GivesTheBadRequestBodyByteForByte(CancellationToken ct)
    {
        byte[] body = [.. "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\""u8, 0xFF, .. "\"}]}"u8];
        OpenAiChatValidationResult result = OpenAiChatRequestValidator.Validate(body, "application/json");
        await Assert.That(result.Error is not null).IsTrue();
        byte[] encoded = ProxyErrorBody.Encode(result.Error!, OpenAiErrorEncoder.LocalErrorType(result.Error!.HttpStatus));
        await Assert.That(Encoding.UTF8.GetString(encoded)).IsEqualTo("""{"error":{"message":"Bad Request","type":"invalid_request_error"}}""");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BomIsAcceptedAndNotPartOfTheParsedDocument(CancellationToken ct)
    {
        byte[] body = [0xEF, 0xBB, 0xBF, .. "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}]}"u8];
        OpenAiChatValidationResult result = OpenAiChatRequestValidator.Validate(body, "application/json");
        await Assert.That(result.Error is null).IsTrue();
        await Assert.That(result.Facts!.HadBom).IsTrue();
        await Assert.That(result.Facts.Model).IsEqualTo("m");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task JsonContentTypeIsCaseInsensitiveAndIgnoresParameters(CancellationToken ct)
    {
        byte[] body = "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}]}"u8.ToArray();
        foreach (string? contentType in new[] { "application/json", "application/json; charset=utf-8", "Application/JSON", "APPLICATION/JSON;foo=bar", " application/json " })
        {
            OpenAiChatValidationResult result = OpenAiChatRequestValidator.Validate(body, contentType);
            await Assert.That(result.Error is null).IsTrue().Because(contentType ?? "null");
        }

        await Assert.That(OpenAiChatRequestValidator.IsJsonContentType("application/json;charset=utf-8")).IsTrue();
        await Assert.That(OpenAiChatRequestValidator.IsJsonContentType("application/jsonp")).IsFalse();
        await Assert.That(OpenAiChatRequestValidator.IsJsonContentType("text/plain")).IsFalse();
        await Assert.That(OpenAiChatRequestValidator.IsJsonContentType(null)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task IntegerDomainMatchesZod(CancellationToken ct)
    {
        await AssertAcceptedAsync("max_tokens", "9007199254740991", ct);
        await AssertAcceptedAsync("max_tokens", "1.0", ct);
        await AssertAcceptedAsync("max_tokens", "-0", ct);
        await AssertAcceptedAsync("max_tokens", "0", ct);
        await AssertAcceptedAsync("n", "1", ct);
        await AssertAcceptedAsync("seed", "-9007199254740991", ct);
        await AssertAcceptedAsync("thinking_budget", "1", ct);

        OpenAiChatValidationResult tooBig = OpenAiChatRequestValidator.Validate(
            "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}],\"max_tokens\":9007199254740992}"u8.ToArray(),
            "application/json");
        await Assert.That(tooBig.Error!.Details![0].Code).IsEqualTo("too_big");

        OpenAiChatValidationResult negativeHuge = OpenAiChatRequestValidator.Validate(
            "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}],\"max_tokens\":-100000000000000000000}"u8.ToArray(),
            "application/json");
        await Assert.That(negativeHuge.Error!.Details!.Count).IsEqualTo(2);
        await Assert.That(negativeHuge.Error.Details[0].Code).IsEqualTo("too_small");
        await Assert.That(negativeHuge.Error.Details[1].Code).IsEqualTo("too_small");

        OpenAiChatValidationResult floatValue = OpenAiChatRequestValidator.Validate(
            "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}],\"max_tokens\":1.5}"u8.ToArray(),
            "application/json");
        await Assert.That(floatValue.Error!.Details![0].Code).IsEqualTo("invalid_type");
        await Assert.That(floatValue.Error.Details[0].Expected).IsEqualTo("int");

        OpenAiChatValidationResult infinityResult = OpenAiChatRequestValidator.Validate(
            "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}],\"max_tokens\":1e400}"u8.ToArray(),
            "application/json");
        await Assert.That(infinityResult.Error!.Details![0].Code).IsEqualTo("invalid_type");
        await Assert.That(infinityResult.Error.Details[0].Message).Contains("Infinity");
    }

    [Test, Timeout(10_000)]
    public async Task ValidEnumAndBoundaryValuesAreAccepted(CancellationToken ct)
    {
        string[] efforts = ["none", "minimal", "low", "medium", "high", "xhigh", "max"];
        foreach (string effort in efforts)
        {
            await AssertFieldAcceptedAsync($"\"reasoning_effort\":\"{effort}\"", ct);
        }

        string[] details = ["low", "high", "auto"];
        foreach (string detail in details)
        {
            await AssertAcceptedBodyAsync($"{{\"model\":\"m\",\"messages\":[{{\"role\":\"user\",\"content\":[{{\"type\":\"image_url\",\"image_url\":{{\"url\":\"u\",\"detail\":\"{detail}\"}}}}]}}]}}", ct);
        }

        foreach (string role in new[] { "user", "assistant", "system", "tool", "developer" })
        {
            string extra = role == "tool" ? ",\"tool_call_id\":\"t\"" : string.Empty;
            await AssertAcceptedBodyAsync($"{{\"model\":\"m\",\"messages\":[{{\"role\":\"{role}\",\"content\":\"x\"{extra}}}]}}", ct);
        }

        await AssertAcceptedBodyAsync("{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}],\"temperature\":2,\"top_p\":1,\"frequency_penalty\":-2,\"presence_penalty\":2,\"logit_bias\":{\"12\":-100},\"stop\":[],\"n\":1,\"seed\":0,\"thinking_budget\":1,\"stream\":false,\"logprobs\":false,\"user\":null,\"response_format\":{\"type\":\"json_object\"},\"tools\":[],\"tool_choice\":\"required\"}", ct);
    }

    [Test, Timeout(10_000)]
    public async Task SchemaValidationPathMatchesScannerFallbackFacts(CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes("""
            {"model":"m","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"u"}}]}],
             "tools":[{"type":"function","function":{"name":"lookup","parameters":{"type":"object"}}}],
             "parallel_tool_calls":true,"reasoning_effort":"high","response_format":{"type":"json_object"}}
            """);
        OpenAiChatValidationResult full = OpenAiChatRequestValidator.Validate(body, "application/json");
        OpenAiChatValidationResult schema = OpenAiChatRequestValidator.ValidateSchema(
            body, "application/json", OpenAiChatRequestValidator.ParseSyntax(body, "application/json"));
        await Assert.That(full.Error is null).IsTrue();
        await Assert.That(schema.Error is null).IsTrue();
        OpenAiChatRequestFacts fast = full.Facts!;
        OpenAiChatRequestFacts guarded = schema.Facts!;
        await Assert.That(guarded.FallbackVision).IsEqualTo(fast.FallbackVision);
        await Assert.That(guarded.FallbackVision).IsTrue();
        await Assert.That(guarded.EffectiveToolCount).IsEqualTo(fast.EffectiveToolCount);
        await Assert.That(guarded.EffectiveToolCount).IsEqualTo(1);
        await Assert.That(guarded.ParallelToolCalls).IsEqualTo(fast.ParallelToolCalls);
        await Assert.That(guarded.ParallelToolCalls).IsTrue();
        await Assert.That(guarded.ReasoningEffortRequested).IsEqualTo(fast.ReasoningEffortRequested);
        await Assert.That(guarded.ReasoningEffortRequested).IsTrue();
        await Assert.That(guarded.StructuredOutputRequested).IsEqualTo(fast.StructuredOutputRequested);
        await Assert.That(guarded.StructuredOutputRequested).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertFieldAcceptedAsync(string field, CancellationToken ct)
    {
        string body = "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}]," + field + "}";
        await AssertAcceptedBodyAsync(body, ct);
    }

    private static async Task AssertAcceptedBodyAsync(string body, CancellationToken ct)
    {
        OpenAiChatValidationResult result = OpenAiChatRequestValidator.Validate(Encoding.UTF8.GetBytes(body), "application/json");
        await Assert.That(result.Error is null).IsTrue().Because(body);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertAcceptedAsync(string field, string literal, CancellationToken ct)
    {
        string body = $"{{\"model\":\"m\",\"messages\":[{{\"role\":\"user\",\"content\":\"x\"}}],\"{field}\":{literal}}}";
        await AssertAcceptedBodyAsync(body, ct);
    }

    private static async Task AssertPathAsync(IReadOnlyList<object> actual, JsonElement expected)
    {
        await Assert.That(actual.Count).IsEqualTo(expected.GetArrayLength());
        for (int index = 0; index < actual.Count; index++)
        {
            JsonElement segment = expected[index];
            if (segment.ValueKind == JsonValueKind.Number)
            {
                await Assert.That(actual[index]).IsEqualTo(segment.GetInt32());
            }
            else
            {
                await Assert.That(actual[index]).IsEqualTo(segment.GetString());
            }
        }
    }
}
