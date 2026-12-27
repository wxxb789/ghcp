using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesToMessagesRequestTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ResponsesToMessages", "*.request.json", "*.cases.json");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ResponsesToMessages");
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
                CrossWireRequestRun run = await CrossWireFixture.RunResponsesToMessagesRequestAsync(requestBody, meta, ct);
                await AssertSubcaseAsync(caseName + "/" + name, run, subcase, ct);
            }

            return;
        }

        byte[] body = await File.ReadAllBytesAsync(basePath + ".request.json", ct);
        CrossWireRequestRun result = await CrossWireFixture.RunResponsesToMessagesRequestAsync(body, meta, ct);
        await AssertSubcaseAsync(caseName, result, null, ct, basePath);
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
