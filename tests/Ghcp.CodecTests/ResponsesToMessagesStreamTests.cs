using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesToMessagesStreamTests
{
    public static IEnumerable<string> CaseNames() =>
        CrossWireFixture.Names("ResponsesToMessages/stream", "*.upstream.sse");

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task StreamCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string directory = CrossWireFixture.DirectoryPath("ResponsesToMessages", "stream");
        string basePath = Path.Combine(directory, caseName);
        JsonElement meta = CrossWireFixture.Meta(basePath + ".meta.json");
        byte[] upstream = await File.ReadAllBytesAsync(basePath + ".upstream.sse", ct);
        (byte[] output, _, _) = await CrossWireFixture.RunResponsesToMessagesStreamAsync(upstream, meta, ct);
        string actual = Encoding.UTF8.GetString(output);
        await CrossWireFixture.AssertSameStreamAsync(caseName, actual, basePath + ".expected.responses.sse", ct);
    }
}
