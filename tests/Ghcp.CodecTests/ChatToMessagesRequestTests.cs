using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ChatToMessagesRequestTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ChatToMessages", "*.request.json", "*.cases.json");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ChatToMessages");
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
                CrossWireRequestRun run = await CrossWireFixture.RunChatToMessagesRequestAsync(requestBody, meta, ct);
                await AssertSubcaseAsync(caseName + "/" + name, run, subcase, ct);
            }

            return;
        }

        byte[] body = await File.ReadAllBytesAsync(basePath + ".request.json", ct);
        CrossWireRequestRun result = await CrossWireFixture.RunChatToMessagesRequestAsync(body, meta, ct);
        await AssertSubcaseAsync(caseName, result, null, ct, basePath);
        if (caseName == "response-format-json-schema")
        {
            await AssertTranslatedResponseFormatAsync(meta, ct);
        }
    }

    private static async Task AssertTranslatedResponseFormatAsync(JsonElement meta, CancellationToken ct)
    {
        const string prefix =
            """{"model":"messages-target","messages":[{"role":"user","content":"hello"}],"max_completion_tokens":16,"response_format":""";
        byte[] textRequest = Encoding.UTF8.GetBytes(prefix + """{"type":"text"}}""");
        CrossWireRequestRun textRun = await CrossWireFixture.RunChatToMessagesRequestAsync(textRequest, meta, ct);
        await Assert.That(textRun.Error).IsNull().Because("Chat -> Messages accepts response_format text");
        JsonElement textRoot = CrossWireFixture.Parse(Encoding.UTF8.GetString(textRun.Body!));
        await Assert.That(textRoot.TryGetProperty("output_config", out _)).IsFalse()
            .Because("TextFormat emits no output_config.format");

        byte[] invalid = Encoding.UTF8.GetBytes(
            prefix + """{"type":"json_schema","json_schema":{"name":"out"}}""" + "}");
        CrossWireRequestRun invalidRun = await CrossWireFixture.RunChatToMessagesRequestAsync(invalid, meta, ct);
        await Assert.That(invalidRun.Error).IsNotNull();
        await Assert.That(invalidRun.Error!.Details is { Count: > 0 }).IsTrue();
        await Assert.That(invalidRun.Error.Details!.Any(static detail =>
            detail.Path.Any(static segment => segment is string value && value == "json_schema")
            && detail.Message.Contains("json_schema", StringComparison.Ordinal))).IsTrue();

        byte[] extra = Encoding.UTF8.GetBytes(
            prefix + """{"type":"json_object","json_schema":{"name":"out","schema":{"type":"object"}}}""" + "}");
        CrossWireRequestRun extraRun = await CrossWireFixture.RunChatToMessagesRequestAsync(extra, meta, ct);
        await Assert.That(extraRun.Error).IsNotNull().Because("Chat -> Messages rejects json_object");
        await Assert.That(extraRun.Effects.Count(static effect =>
            effect == "lossy_field_ignored:response_format.json_schema")).IsEqualTo(1)
            .Because("json_object with extra json_schema must still be counted once");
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
                basePath + ".expected.messages.json",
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

        await Assert.That(run.Headers.TryGetValue("X-Initiator", out string? initiator) ? initiator : null)
            .IsEqualTo("agent")
            .Because(caseName + ": X-Initiator");
    }
}
