using System.Text.Json;
using Ghcp.Kernel.JsonText;

namespace Ghcp.CodecTests;

public sealed class PendingTextFixtureTests
{
    private static readonly byte[] ObsoleteText = "until the Chat and Responses paths exist"u8.ToArray();

    [Test]
    [Timeout(10_000)]
    public async Task ObsoleteNonNativeMessageIsAbsentFromJsonFixtureLeaves(CancellationToken ct)
    {
        string tests = Path.Combine(RepoRoot(), "tests");
        List<string> offenders = [];
        int scanned = 0;
        foreach (string project in Directory.EnumerateDirectories(tests))
        {
            string fixtures = Path.Combine(project, "Fixtures");
            if (!Directory.Exists(fixtures))
            {
                continue;
            }

            foreach (string fixture in Directory.EnumerateFiles(fixtures, "*.json", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                scanned++;
                if (File.ReadAllBytes(fixture).AsSpan().IndexOf(ObsoleteText) < 0)
                {
                    continue;
                }

                try
                {
                    using FileStream stream = File.OpenRead(fixture);
                    using JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 1024 });
                    if (ContainsObsoleteText(document.RootElement))
                    {
                        offenders.Add(Path.GetRelativePath(tests, fixture));
                    }
                }
                catch (JsonException)
                {
                    // Some validation input fixtures intentionally carry malformed JSON. They have no JSON leaves.
                }
            }
        }

        await Assert.That(scanned).IsGreaterThan(0);
        await Assert.That(offenders).IsEmpty().Because(string.Join(Environment.NewLine, offenders));
    }

    private static bool ContainsObsoleteText(JsonElement element)
    {
        const string pending = "until the Chat and Responses paths exist";
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return JsonText.TryReadString(element, out string value) && value.Contains(pending, StringComparison.Ordinal);
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(ContainsObsoleteText);
            case JsonValueKind.Object:
                return element.EnumerateObject().Any(property => ContainsObsoleteText(property.Value));
            default:
                return false;
        }
    }

    private static string RepoRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found from the CodecTests output directory.");
    }
}
