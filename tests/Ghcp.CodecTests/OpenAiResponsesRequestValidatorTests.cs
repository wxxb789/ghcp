using System.Text;
using System.Text.Json;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class OpenAiResponsesRequestValidatorTests
{
    public static IEnumerable<string> InvalidCaseNames()
    {
        string directory = FixtureJson.FixtureDirectory("OpenAiResponsesProtocol", "invalid");
        foreach (string path in Directory.GetFiles(directory, "*.in.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".in.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(InvalidCaseNames)), Timeout(10_000)]
    public async Task InvalidFixtureMatchesOracleAndExpected(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("OpenAiResponsesProtocol", "invalid");
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        string? contentType = meta.RootElement.GetProperty("contentType").ValueKind == JsonValueKind.Null
            ? null
            : meta.RootElement.GetProperty("contentType").GetString();
        bool inputTokens = meta.RootElement.GetProperty("inputTokens").GetBoolean();
        bool applyPatch = meta.RootElement.GetProperty("applyPatch").GetBoolean();

        OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(
            body,
            contentType,
            applyPatch,
            inputTokens);

        await Assert.That(result.Error).IsNotNull().Because(caseName);
        ProxyError error = result.Error!;
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Param).IsEqualTo(inputTokens
            ? OpenAiResponsesRequestValidator.InputTokensContext
            : OpenAiResponsesRequestValidator.CreateContext);
        await Assert.That(error.Message).IsEqualTo("Invalid request payload");

        string actual = FormatError(error);
        string expected = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".error.json"), ct);
        await Assert.That(FixtureJson.CanonicalEqual(actual, expected))
            .IsTrue()
            .Because($"{caseName}: actual {actual} expected {expected}");

        string oracle = await File.ReadAllTextAsync(Path.Combine(directory, caseName + ".oracle.json"), ct);
        JsonElement patched = FixtureJson.ApplyDeltaPatches(
            JsonElement.Parse(oracle),
            meta.RootElement.GetProperty("deltas"));
        await Assert.That(FixtureJson.CanonicalEqual(patched, JsonElement.Parse(expected))).IsTrue().Because(caseName);
    }

    [Test, Timeout(10_000)]
    public async Task AllNullsBodyIsAcceptedAndParsesFacts(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","background":null,"instructions":null,"input":null,"conversation":null,"previous_response_id":null,"tools":null,"tool_choice":null,"temperature":null,"top_p":null,"max_output_tokens":null,"max_tool_calls":null,"metadata":null,"stream":null,"stream_options":null,"safety_identifier":null,"prompt_cache_key":null,"prompt_cache_options":null,"prompt_cache_retention":null,"truncation":null,"parallel_tool_calls":null,"store":null,"user":null,"prompt":null,"text":null,"reasoning":null,"context_management":null,"include":null,"service_tier":null,"unknown_extra":{"a":1}}
            """;
        OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body),
            "application/json",
            true);
        await Assert.That(result.Error).IsNull();
        await Assert.That(result.Facts!.Model).IsEqualTo("gpt-4.1");
        await Assert.That(result.Facts.StreamNull).IsTrue();
        await Assert.That(result.Facts.StoreChanged).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MetadataKeysValidateInJsPropertyEnumerationOrder(CancellationToken ct)
    {
        const string mixed = """{"model":"gpt-4.1","input":"hi","metadata":{"b":1,"2":false,"a":2,"1":false,"0":3,"4294967294":4,"4294967295":5,"01":6,"-1":7}}""";
        OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(mixed),
            "application/json",
            true);
        await Assert.That(result.Error).IsNotNull();
        string actual = string.Join(
            ",",
            result.Error!.Details!.Select(static detail => string.Join(".", detail.Path.Select(static segment => segment.ToString()))));
        await Assert.That(actual).IsEqualTo(
            "metadata.0,metadata.1,metadata.2,metadata.4294967294,metadata.b,metadata.a,metadata.4294967295,metadata.01,metadata.-1");

        const string two = """{"model":"gpt-4.1","input":"hi","metadata":{"2":false,"1":false}}""";
        OpenAiResponsesValidationResult twoResult = OpenAiResponsesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(two),
            "application/json",
            true);
        string twoActual = string.Join(
            ",",
            twoResult.Error!.Details!.Select(static detail => string.Join(".", detail.Path.Select(static segment => segment.ToString()))));
        await Assert.That(twoActual).IsEqualTo("metadata.1,metadata.2");

        var capped = new StringBuilder("""{"model":"gpt-4.1","input":"hi","metadata":{""");
        for (int index = 0; index < 150; index++)
        {
            if (index > 0)
            {
                capped.Append(',');
            }

            capped.Append("\"n").Append(index).Append("\":1");
        }

        for (int index = 59; index >= 0; index--)
        {
            capped.Append(",\"").Append(index).Append("\":1");
        }

        capped.Append("}}");
        OpenAiResponsesValidationResult cappedResult = OpenAiResponsesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(capped.ToString()),
            "application/json",
            true);
        await Assert.That(cappedResult.Error!.Details!.Count).IsEqualTo(OpenAiResponsesRequestValidator.MaximumDetails + 1);
        await Assert.That(cappedResult.Error.Details[^1].Code).IsEqualTo("too_many_issues");
        for (int index = 0; index < 60; index++)
        {
            await Assert.That(cappedResult.Error.Details[index].Path[1]).IsEqualTo(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InputTokensModelIsOptionalAndNullable(CancellationToken ct)
    {
        foreach (string body in new[] { "{}", """{"model":null,"input":"hi"}""", """{"model":"unknown-model","input":"hi"}""" })
        {
            OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(
                Encoding.UTF8.GetBytes(body),
                "application/json",
                true,
                inputTokensMode: true);
            await Assert.That(result.Error).IsNull().Because(body);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ToolChoiceReferenceRules(CancellationToken ct)
    {
        static OpenAiResponsesValidationResult Check(string body, bool applyPatch) =>
            OpenAiResponsesRequestValidator.Validate(Encoding.UTF8.GetBytes(body), "application/json", applyPatch);

        OpenAiResponsesValidationResult noTools = Check("""{"model":"m","tool_choice":{"type":"function","name":"apply_patch"}}""", true);
        await Assert.That(noTools.Error).IsNull();
        OpenAiResponsesValidationResult on = Check("""{"model":"m","tools":[{"type":"custom","name":"apply_patch"}],"tool_choice":{"type":"function","name":"apply_patch"}}""", true);
        await Assert.That(on.Error).IsNull();
        OpenAiResponsesValidationResult off = Check("""{"model":"m","tools":[{"type":"custom","name":"apply_patch"}],"tool_choice":{"type":"function","name":"apply_patch"}}""", false);
        await Assert.That(off.Error).IsNotNull();
        await Assert.That(off.Error!.Details!.Single().Message).IsEqualTo("tool_choice.name must reference a declared function tool");
        OpenAiResponsesValidationResult custom = Check("""{"model":"m","tools":[{"type":"custom","name":"c"}],"tool_choice":{"type":"custom","name":"c"}}""", true);
        await Assert.That(custom.Error).IsNull();
        OpenAiResponsesValidationResult customMismatch = Check("""{"model":"m","tools":[{"type":"function","name":"c"}],"tool_choice":{"type":"custom","name":"c"}}""", true);
        await Assert.That(customMismatch.Error!.Details!.Single().Message).IsEqualTo("tool_choice.name must reference a declared custom tool");
        OpenAiResponsesValidationResult typedApplyPatch = Check("""{"model":"m","tools":[{"type":"custom","name":"apply_patch"}],"tool_choice":{"type":"custom","name":"apply_patch"}}""", true);
        await Assert.That(typedApplyPatch.Error).IsNull();
        OpenAiResponsesValidationResult emptyTools = Check("""{"model":"m","tools":[],"tool_choice":{"type":"function","name":"apply_patch"}}""", true);
        await Assert.That(emptyTools.Error).IsNotNull();

        OpenAiResponsesValidationResult mcpWithName = Check("""{"model":"m","tools":[{"type":"mcp","server_label":"s","name":"tool_a"}],"tool_choice":{"type":"mcp","server_label":"s","name":"tool_a"}}""", true);
        await Assert.That(mcpWithName.Error).IsNotNull();
        await Assert.That(mcpWithName.Error!.Details!.Single().Message)
            .IsEqualTo("tool_choice.name must reference a declared function tool");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ValidationIssueBufferCapsCollectionDuringTraversal(CancellationToken ct)
    {
        var buffer = new OpenAiResponsesRequestValidator.IssueBuffer();
        for (int index = 0; index < OpenAiResponsesRequestValidator.MaximumDetails; index++)
        {
            buffer.Add(["input", index], "custom", "first", null);
        }

        buffer.Add(["input", 0], "custom", "first", null);
        buffer.Add(["overflow"], "invalid_type", "later aborting issue", "string");
        await Assert.That(buffer.Count).IsEqualTo(OpenAiResponsesRequestValidator.MaximumDetails);
        await Assert.That(buffer.HasAborted).IsTrue();
        await Assert.That(buffer.Items.Select(static issue => issue.Path)).IsNotEmpty();

        var body = new StringBuilder("""{"model":"m","input":[""");
        for (int index = 0; index < 5_000; index++)
        {
            if (index > 0)
            {
                body.Append(',');
            }

            body.Append('5');
        }

        body.Append("]}");
        OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body.ToString()),
            "application/json",
            true);
        await Assert.That(result.Error).IsNotNull();
        await Assert.That(result.Error!.Details!.Count).IsEqualTo(OpenAiResponsesRequestValidator.MaximumDetails + 1);
        await Assert.That(result.Error.Details[^1].Code).IsEqualTo("too_many_issues");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateKeysInvalidUtf8AndMalformedAreBadRequest(CancellationToken ct)
    {
        byte[] invalidUtf8 = [.. Encoding.UTF8.GetBytes("{\"model\":\""), 0xC3, 0x28, .. Encoding.UTF8.GetBytes("\"}")];
        foreach (byte[] body in new[]
        {
            Encoding.UTF8.GetBytes("""{"model":"a","model":"b"}"""),
            invalidUtf8,
            Encoding.UTF8.GetBytes("not json"),
            [],
        })
        {
            OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(body, "application/json", true);
            await Assert.That(result.Error).IsNotNull();
            await Assert.That(result.Error!.HttpStatus).IsEqualTo(400);
            await Assert.That(result.Error.Message).IsEqualTo("Bad Request");
            await Assert.That(result.Error.Details).IsNull();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContentTypeRuleMatchesContract(CancellationToken ct)
    {
        const string body = """{"model":"m","input":"hi"}""";
        OpenAiResponsesValidationResult missing = OpenAiResponsesRequestValidator.Validate(Encoding.UTF8.GetBytes(body), null, true);
        OpenAiResponsesValidationResult text = OpenAiResponsesRequestValidator.Validate(Encoding.UTF8.GetBytes(body), "text/plain", true);
        OpenAiResponsesValidationResult upper = OpenAiResponsesRequestValidator.Validate(Encoding.UTF8.GetBytes(body), "Application/JSON; charset=utf-8", true);
        OpenAiResponsesValidationResult span = OpenAiResponsesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body),
            "application/json; charset=utf-8",
            true);
        await Assert.That(missing.Error!.Details!.Single().Message)
            .IsEqualTo("Invalid input: expected object, received undefined");
        await Assert.That(text.Error!.Details!.Single().Message)
            .IsEqualTo("Invalid input: expected object, received string");
        await Assert.That(upper.Error).IsNull();
        await Assert.That(span.Error).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BomIsAccepted(CancellationToken ct)
    {
        byte[] body =
        [
            0xEF, 0xBB, 0xBF,
            .. Encoding.UTF8.GetBytes("""{"model":"m","input":"hi","temperature":2.0,"max_output_tokens":0}"""),
        ];
        OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(body, "application/json", true);
        await Assert.That(result.Error).IsNull();
        await Assert.That(result.Facts!.HadBom).IsTrue();
        await Assert.That(result.Facts.MaxOutputTokens).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownItemTypeAndNullCallIdAreAccepted(CancellationToken ct)
    {
        const string body = """
            {"model":"m","input":[{"type":"custom_item","role":"user","custom":1},{"type":"function_call_output","call_id":null,"output":"x"},{"role":"user","content":[{"type":"unknown_part","foo":1}]}]}
            """;
        OpenAiResponsesValidationResult result = OpenAiResponsesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body),
            "application/json",
            true);
        await Assert.That(result.Error).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static string FormatError(ProxyError error)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("message", error.Message);
            writer.WriteString("type", "invalid_request_error");
            writer.WriteString("param", error.Param);
            writer.WriteStartArray("details");
            foreach (ProxyErrorDetail detail in error.Details!)
            {
                writer.WriteStartObject();
                writer.WriteStartArray("path");
                foreach (object segment in detail.Path)
                {
                    if (segment is int index)
                    {
                        writer.WriteNumberValue(index);
                    }
                    else
                    {
                        writer.WriteStringValue(segment.ToString());
                    }
                }

                writer.WriteEndArray();
                writer.WriteString("message", detail.Message);
                writer.WriteString("code", detail.Code);
                if (detail.Expected is not null)
                {
                    writer.WriteString("expected", detail.Expected);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
