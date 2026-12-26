using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ChatToResponsesResponseTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ChatToResponses/response", "*.upstream.json");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task ResponseCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ChatToResponses", "response");
        string basePath = Path.Combine(directory, caseName);
        JsonElement meta = CrossWireFixture.Meta(basePath + ".meta.json");
        byte[] upstream = await CrossWireFixture.ReadUpstreamAsync(basePath + ".upstream.json", ct);
        (byte[]? body, var error, List<string> effects) =
            await CrossWireFixture.RunChatToResponsesResponseAsync(upstream, meta, ct);
        string errorPath = basePath + ".expected.error.json";
        if (error is not null)
        {
            await Assert.That(File.Exists(errorPath)).IsTrue()
                .Because($"{caseName}: unexpected rejection {error.Message}");
            int expectedStatus = meta.GetProperty("expectedStatus").GetInt32();
            await Assert.That(error.HttpStatus).IsEqualTo(expectedStatus).Because(caseName + ": status");
            string actual = Encoding.UTF8.GetString(Ghcp.Features.OpenAiChatProtocol.OpenAiErrorEncoder.Encode(error));
            string expected = await File.ReadAllTextAsync(errorPath, ct);
            bool equal = FixtureJson.CanonicalEqual(CrossWireFixture.Parse(actual), CrossWireFixture.Parse(expected));
            await Assert.That(equal).IsTrue().Because($"{caseName}: actual {actual} expected {expected}");
            return;
        }

        await Assert.That(File.Exists(errorPath)).IsFalse().Because(caseName + ": expected a rejection");
        string actualText = CrossWireFixture.Normalize(Encoding.UTF8.GetString(body!));
        string expectedText = CrossWireFixture.Normalize(await File.ReadAllTextAsync(basePath + ".expected.chat.json", ct));
        bool matches = FixtureJson.CanonicalEqual(CrossWireFixture.Parse(actualText), CrossWireFixture.Parse(expectedText));
        await Assert.That(matches).IsTrue().Because($"{caseName}: actual {actualText} expected {expectedText}");
        _ = effects;
    }
}
