using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ChatToResponsesStreamTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ChatToResponses/stream", "*.upstream.sse");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task StreamCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ChatToResponses", "stream");
        string basePath = Path.Combine(directory, caseName);
        JsonElement meta = CrossWireFixture.Meta(basePath + ".meta.json");
        byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
        (byte[] output, var error, List<string> effects) =
            await CrossWireFixture.RunChatToResponsesStreamAsync(upstream, meta, ct);
        string actual = Encoding.UTF8.GetString(output);
        string errorPath = basePath + ".expected.error.sse";
        if (error is not null)
        {
            await Assert.That(File.Exists(errorPath)).IsTrue()
                .Because($"{caseName}: unexpected rejection {error.Message}");
            await CrossWireFixture.AssertSameStreamAsync(caseName, actual, errorPath, ct);
            return;
        }

        await Assert.That(File.Exists(errorPath)).IsFalse().Because(caseName + ": expected a rejection");
        await CrossWireFixture.AssertSameStreamAsync(caseName, actual, basePath + ".expected.chat.sse", ct);
        _ = effects;
    }
}
