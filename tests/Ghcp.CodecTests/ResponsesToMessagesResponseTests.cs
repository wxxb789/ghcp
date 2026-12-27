using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesToMessagesResponseTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ResponsesToMessages/response", "*.upstream.json", "*.cases.json");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task ResponseCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ResponsesToMessages", "response");
        string basePath = Path.Combine(directory, caseName);
        JsonElement meta = CrossWireFixture.Meta(basePath + ".meta.json");
        string casesPath = basePath + ".cases.json";
        if (File.Exists(casesPath))
        {
            using JsonDocument cases = FixtureJson.ReadDocument(casesPath);
            foreach (JsonElement subcase in cases.RootElement.EnumerateArray())
            {
                byte[] upstream = Encoding.UTF8.GetBytes(subcase.GetProperty("upstream").GetRawText());
                (byte[]? body, var error, _) =
                    await CrossWireFixture.RunResponsesToMessagesResponseAsync(upstream, meta, ct);
                await AssertSubcaseAsync(caseName, subcase, body, error, ct);
            }

            return;
        }

        byte[] rawUpstream = await File.ReadAllBytesAsync(basePath + ".upstream.json", ct);
        (byte[]? result, var resultError, _) =
            await CrossWireFixture.RunResponsesToMessagesResponseAsync(rawUpstream, meta, ct);
        await AssertSubcaseAsync(caseName, null, result, resultError, ct, basePath + ".expected.responses.json", basePath + ".expected.error.json");
    }

    private static async Task AssertSubcaseAsync(
        string caseName,
        JsonElement? subcase,
        byte[]? body,
        Ghcp.Kernel.ProxyErrors.ProxyError? error,
        CancellationToken ct,
        string? expectedPath = null,
        string? errorPath = null)
    {
        if (error is not null)
        {
            await Assert.That(subcase?.TryGetProperty("error", out JsonElement inlineError) == true
                    || (errorPath is not null && File.Exists(errorPath))).IsTrue()
                .Because(caseName + ": unexpected rejection " + error.Message);
            if (subcase?.TryGetProperty("error", out JsonElement inlineExpected) == true)
            {
                await CrossWireFixture.AssertErrorAsync(caseName, error, inlineExpected);
            }
            else
            {
                string actual = Encoding.UTF8.GetString(Ghcp.Features.OpenAiChatProtocol.OpenAiErrorEncoder.Encode(error));
                await CrossWireFixture.AssertCanonicalJsonAsync(caseName, actual, errorPath!, ct);
            }

            return;
        }

        string expectedText = subcase?.TryGetProperty("expected", out JsonElement inlineBody) == true
            ? inlineBody.GetRawText()
            : await File.ReadAllTextAsync(expectedPath!, ct);
        string actualText = Encoding.UTF8.GetString(body!);
        string normalizedActual = CrossWireFixture.Normalize(actualText);
        string normalizedExpected = CrossWireFixture.Normalize(expectedText);
        bool matches = FixtureJson.CanonicalEqual(CrossWireFixture.Parse(normalizedActual), CrossWireFixture.Parse(normalizedExpected));
        await Assert.That(matches).IsTrue().Because($"{caseName}: actual {normalizedActual} expected {normalizedExpected}");
    }
}
