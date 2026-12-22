using System.Collections.Concurrent;
using System.Text.Json;
using Ghcp.Kernel.JsonText;

namespace Ghcp.CodecTests;

public sealed class PendingTextFixtureTests
{
    [Test]
    [Timeout(10_000)]
    public async Task ObsoleteNonNativeMessageIsAbsentFromJsonFixtureLeaves(CancellationToken ct)
    {
        string tests = Path.Combine(RepoRoot(), "tests");
        var offenders = new ConcurrentBag<string>();
        int scanned = 0;
        string[] fixtures = [.. Directory.EnumerateDirectories(tests)
            .Select(project => Path.Combine(project, "Fixtures"))
            .Where(Directory.Exists)
            .SelectMany(fixtures => Directory.EnumerateFiles(fixtures, "*.json", SearchOption.AllDirectories))];
        Parallel.ForEach(fixtures, new ParallelOptions { CancellationToken = ct }, fixture =>
        {
            Interlocked.Increment(ref scanned);
            try
            {
                byte[] bytes = File.ReadAllBytes(fixture);
                ReadOnlySpan<byte> json = bytes.AsSpan();
                if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF)
                {
                    json = json[3..];
                }

                if (ContainsObsoleteText(json))
                {
                    offenders.Add(Path.GetRelativePath(tests, fixture));
                }
            }
            catch (JsonException)
            {
                // Some validation input fixtures intentionally carry malformed JSON. They have no JSON leaves.
            }
        });

        await Assert.That(scanned).IsGreaterThan(0);
        await Assert.That(offenders).IsEmpty().Because(string.Join(Environment.NewLine, offenders));
    }

    private static bool ContainsObsoleteText(ReadOnlySpan<byte> json)
    {
        const string pending = "until the Chat and Responses paths exist";
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 1024 });
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.String
                && JsonText.TryReadString(ref reader, out string value)
                && value.Contains(pending, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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
