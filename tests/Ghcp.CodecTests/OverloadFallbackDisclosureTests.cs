using System.Text;
using System.Text.Json;
using Ghcp.Features.GenerativePipeline;

namespace Ghcp.CodecTests;

public sealed class OverloadFallbackDisclosureTests
{
    public static IEnumerable<(string Name, string Target, bool Stream, string Input, string Expected)> Cases()
    {
        string path = Path.Combine(FixtureJson.FixtureDirectory("GenerativePipeline"), "OverloadFallback", "disclosure.oracle.json");
        using JsonDocument document = FixtureJson.ReadDocument(path);
        string target = document.RootElement.GetProperty("target").GetString()!;
        foreach (JsonElement row in document.RootElement.GetProperty("disclosures").EnumerateArray())
        {
            yield return (row.GetProperty("name").GetString()!, target, row.GetProperty("stream").GetBoolean(),
                row.GetProperty("input").GetString()!, row.GetProperty("expected").GetString()!);
        }
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task DisclosureReplacesOnlyKnownStringFields(
        string name, string target, bool stream, string input, string expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var disclosure = new OverloadFallbackModelDisclosure(target);
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        ReadOnlyMemory<byte> body = stream ? disclosure.RewriteData(bytes) : disclosure.RewriteJson(bytes);
        string actual = Encoding.UTF8.GetString(body.Span);
        if (input == expected)
        {
            await Assert.That(actual).IsEqualTo(expected).Because(name);
        }
        else
        {
            await Assert.That(FixtureJson.CanonicalEqual(actual, expected)).IsTrue().Because($"{name}: {actual}");
        }
    }
}
