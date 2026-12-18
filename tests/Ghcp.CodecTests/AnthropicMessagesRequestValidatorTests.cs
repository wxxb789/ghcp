using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class AnthropicMessagesRequestValidatorTests
{
    public static IEnumerable<string> InvalidCaseNames()
    {
        string directory = FixtureJson.FixtureDirectory("AnthropicMessagesProtocol", "invalid");
        foreach (string path in Directory.GetFiles(directory, "*.in.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            yield return Path.GetFileName(path)[..^".in.json".Length];
        }
    }

    [Test, MethodDataSource(nameof(InvalidCaseNames)), Timeout(10_000)]
    public async Task InvalidFixtureMatchesOracleAndExpected(string caseName, CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("AnthropicMessagesProtocol", "invalid");
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(directory, caseName + ".in.json"), ct);
        using JsonDocument meta = FixtureJson.ReadDocument(Path.Combine(directory, caseName + ".meta.json"));
        string? contentType = meta.RootElement.GetProperty("contentType").ValueKind == JsonValueKind.Null
            ? null
            : meta.RootElement.GetProperty("contentType").GetString();
        bool acceptToolReference = meta.RootElement.TryGetProperty("acceptToolReference", out JsonElement accept)
            && accept.ValueKind == JsonValueKind.True;

        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(
            body,
            contentType,
            acceptToolReference);

        await Assert.That(result.Error).IsNotNull().Because(caseName);
        ProxyError error = result.Error!;
        await Assert.That(error.HttpStatus).IsEqualTo(meta.RootElement.GetProperty("expectedStatus").GetInt32());
        await Assert.That(error.Param).IsEqualTo(AnthropicMessagesRequestValidator.Context);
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
        await Assert.That(FixtureJson.CanonicalEqual(patched, JsonElement.Parse(expected)))
            .IsTrue()
            .Because(caseName);
    }

    [Test, Timeout(10_000)]
    public async Task AllBlockTypesForEveryRoleAreAccepted(CancellationToken ct)
    {
        const string valid = """
            {
              "model":"claude-opus-5.5",
              "max_tokens":16,
              "system":[{"type":"text","text":"s"}],
              "metadata":{"user_id":"u","extra":1},
              "stop_sequences":["x"],
              "stream":false,
              "temperature":1,
              "top_p":0.5,
              "top_k":2,
              "service_tier":"auto",
              "thinking":{"type":"adaptive"},
              "output_config":{"effort":"high","x":1,"format":{"type":"json_schema","schema":{"type":"object"},"name":"n","description":null,"strict":true}},
              "tools":[{"name":"t","description":"d","input_schema":{"type":"object"}},{"type":"web_search_20250305"}],
              "tool_choice":{"type":"tool","name":"t"},
              "messages":[
                {"role":"user","content":[
                  {"type":"text","text":"hello"},
                  {"type":"image","source":{"type":"base64","media_type":"image/png","data":"x"}},
                  {"type":"search_result","source":"s","title":"t","content":[{"type":"text","text":"x"}]},
                  {"type":"tool_result","tool_use_id":"t","content":"r","is_error":false},
                  {"type":"mcp_tool_result","tool_use_id":"m","content":[{"type":"text","text":"r"}]},
                  {"type":"web_search_tool_result","tool_use_id":"w","content":{"type":"web_search_result_page"}},
                  {"type":"document","source":{"type":"text","data":"d"}}
                ]},
                {"role":"assistant","content":[
                  {"type":"text","text":"a"},
                  {"type":"thinking","thinking":"t","signature":"s"},
                  {"type":"redacted_thinking","data":"d"},
                  {"type":"tool_use","id":"i","name":"n","input":{}},
                  {"type":"server_tool_use","id":"i","name":"n","input":{}},
                  {"type":"mcp_tool_use","id":"i","name":"n","input":{},"server_name":"s"},
                  {"type":"mcp_tool_result","tool_use_id":"m","content":"r"},
                  {"type":"tool_search_tool_result","tool_use_id":"t","content":null}
                ]},
                {"role":"system","content":[{"type":"text","text":"s"},{"type":"tool_addition","tool":{"type":"advisor"}}]}
              ]
            }
            """;
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(valid),
            "application/json",
            acceptToolReference: true);

        await Assert.That(result.Error).IsNull();
        await Assert.That(result.Facts).IsNotNull();
        await Assert.That(result.Facts!.Model).IsEqualTo("claude-opus-5.5");
        await Assert.That(result.Facts.OutputConfigFormatPresent).IsTrue();
        await Assert.That(result.Facts.FormatStrictPresent).IsTrue();
        await Assert.That(result.Facts.FormatDescriptionPresent).IsTrue();
        await Assert.That(result.Facts.FormatNamePresent).IsTrue();
        await Assert.That(result.Facts.Effort).IsEqualTo("high");
        await Assert.That(result.Facts.EffortPresent).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ToolReferenceIsAcceptedWhenConfigured(CancellationToken ct)
    {
        const string body = """
            {"model":"claude-opus-5.5","max_tokens":1,"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":[{"type":"tool_reference","tool_name":"x"}]}]}]}
            """;
        AnthropicMessagesValidationResult rejected = AnthropicMessagesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body),
            "application/json");
        AnthropicMessagesValidationResult accepted = AnthropicMessagesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body),
            "application/json",
            acceptToolReference: true);

        await Assert.That(rejected.Error).IsNotNull();
        await Assert.That(rejected.Error!.Details!.Single().Code).IsEqualTo("custom");
        await Assert.That(accepted.Error).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DuplicateKeysAreBadRequest(CancellationToken ct)
    {
        const string body = """{"model":"a","model":"b","messages":[{"role":"user","content":"x"}],"max_tokens":1}""";
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(body),
            "application/json");

        await Assert.That(result.Error).IsNotNull();
        await Assert.That(result.Error!.HttpStatus).IsEqualTo(400);
        await Assert.That(result.Error.Message).IsEqualTo("Bad Request");
        await Assert.That(result.Error.Details).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidUtf8AndMalformedJsonAreBadRequest(CancellationToken ct)
    {
        byte[] invalidUtf8 = [.. Encoding.UTF8.GetBytes("{\"model\":\""), 0xC3, 0x28, .. Encoding.UTF8.GetBytes("\"}")];
        foreach (byte[] body in new[] { invalidUtf8, Encoding.UTF8.GetBytes("not json"), [] })
        {
            AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(body, "application/json");
            await Assert.That(result.Error).IsNotNull();
            await Assert.That(result.Error!.HttpStatus).IsEqualTo(400);
            await Assert.That(result.Error.Message).IsEqualTo("Bad Request");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContentTypeRuleMatchesChatDelta(CancellationToken ct)
    {
        const string body = """{"model":"m","messages":[{"role":"user","content":"x"}],"max_tokens":1}""";
        AnthropicMessagesValidationResult missing = AnthropicMessagesRequestValidator.Validate(Encoding.UTF8.GetBytes(body), null);
        AnthropicMessagesValidationResult text = AnthropicMessagesRequestValidator.Validate(Encoding.UTF8.GetBytes(body), "text/plain");
        AnthropicMessagesValidationResult upper = AnthropicMessagesRequestValidator.Validate(Encoding.UTF8.GetBytes(body), "Application/JSON; charset=utf-8");

        await Assert.That(missing.Error!.Details!.Single().Message)
            .IsEqualTo("Invalid input: expected object, received undefined");
        await Assert.That(text.Error!.Details!.Single().Message)
            .IsEqualTo("Invalid input: expected object, received string");
        await Assert.That(upper.Error).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BomIsAcceptedAndNumericIntegerEdgesAreAccepted(CancellationToken ct)
    {
        byte[] body =
        [
            0xEF, 0xBB, 0xBF,
            .. Encoding.UTF8.GetBytes("""{"model":"m","messages":[{"role":"user","content":"x"}],"max_tokens":-0.0,"top_k":2.0}"""),
        ];
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(body, "application/json");

        await Assert.That(result.Error).IsNull();
        await Assert.That(result.Facts!.HadBom).IsTrue();
        await Assert.That(result.Facts.MaxTokens).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LegacyOutputFormatIsValidatedAndNullIsAccepted(CancellationToken ct)
    {
        const string valid = """{"model":"m","messages":[{"role":"user","content":"x"}],"max_tokens":1,"output_format":{"type":"json_schema","schema":{}}}""";
        const string nullFormat = """{"model":"m","messages":[{"role":"user","content":"x"}],"max_tokens":1,"output_format":null}""";
        const string extra = """{"model":"m","messages":[{"role":"user","content":"x"}],"max_tokens":1,"output_format":{"type":"json_schema","schema":{},"extra":1}}""";

        AnthropicMessagesValidationResult ok = AnthropicMessagesRequestValidator.Validate(Encoding.UTF8.GetBytes(valid), "application/json");
        AnthropicMessagesValidationResult nullOk = AnthropicMessagesRequestValidator.Validate(Encoding.UTF8.GetBytes(nullFormat), "application/json");
        AnthropicMessagesValidationResult rejected = AnthropicMessagesRequestValidator.Validate(Encoding.UTF8.GetBytes(extra), "application/json");

        await Assert.That(ok.Error).IsNull();
        await Assert.That(ok.Facts!.OutputFormatPresent).IsTrue();
        await Assert.That(ok.Facts.EffectiveFormatPresent).IsTrue();
        await Assert.That(nullOk.Error).IsNull();
        await Assert.That(nullOk.Facts!.OutputFormatNull).IsTrue();
        await Assert.That(nullOk.Facts.EffectiveFormatPresent).IsFalse();
        await Assert.That(rejected.Error).IsNotNull();
        ProxyErrorDetail detail = rejected.Error!.Details![0];
        await Assert.That(detail.Path.SequenceEqual(new object[] { "output_format" })).IsTrue();
        await Assert.That(detail.Code).IsEqualTo("unrecognized_keys");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DetailsAreTruncatedAtTwoHundred(CancellationToken ct)
    {
        var builder = new StringBuilder("""{"model":"m","messages":[""");
        for (int index = 0; index < 120; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append("""{"role":"user","content":[{"type":"bogus"}]}""");
        }

        builder.Append("""],"max_tokens":1}""");
        AnthropicMessagesValidationResult result = AnthropicMessagesRequestValidator.Validate(
            Encoding.UTF8.GetBytes(builder.ToString()),
            "application/json");

        await Assert.That(result.Error).IsNotNull();
        await Assert.That(result.Error!.Details!.Count).IsEqualTo(201);
        await Assert.That(result.Error.Details[^1].Code).IsEqualTo("too_many_issues");
        await Assert.That(result.Error.Details[^1].Path.Count).IsEqualTo(0);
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
