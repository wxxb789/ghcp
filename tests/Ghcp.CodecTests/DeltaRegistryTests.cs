using System.Collections.Frozen;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class DeltaRegistryTests
{
    [Test, Timeout(10_000)]
    public async Task FixtureDeltasDoNotIncludeRetiredQueueDelta(CancellationToken ct)
    {
        string tests = Path.Combine(OracleProvenanceTests.FindRepoRoot(), "tests");
        var problems = new List<string>();
        foreach (string project in Directory.EnumerateDirectories(tests))
        {
            string fixtures = Path.Combine(project, "Fixtures");
            if (!Directory.Exists(fixtures))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(fixtures, "*.json", SearchOption.AllDirectories))
            {
                if (!file.EndsWith(".expected.json", StringComparison.Ordinal) && !file.EndsWith("meta.json", StringComparison.Ordinal))
                {
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("deltas", out JsonElement deltas)
                    && deltas.EnumerateArray().Any(delta => delta.GetProperty("id").ValueEquals("queue-pending")))
                {
                    problems.Add(Path.GetRelativePath(tests, file));
                }
            }
        }

        await Assert.That(problems).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task NamedAllowlistsOnlyContainActiveParityDeltas(CancellationToken ct)
    {
        (string Name, FrozenSet<string> Ids)[] registries =
        [
            (nameof(DeltaIds.ChatWire), DeltaIds.ChatWire),
            (nameof(DeltaIds.ChatFrames), DeltaIds.ChatFrames),
            (nameof(DeltaIds.ChatValidator), DeltaIds.ChatValidator),
            (nameof(DeltaIds.MessagesWire), DeltaIds.MessagesWire),
            (nameof(DeltaIds.ResponsesWire), DeltaIds.ResponsesWire),
            (nameof(DeltaIds.ErrorRoute), DeltaIds.ErrorRoute),
            (nameof(DeltaIds.ResponsesResources), DeltaIds.ResponsesResources),
            (nameof(FixtureJson.AllowedTranslationDeltas),
                FixtureJson.AllowedTranslationDeltas.ToFrozenSet(StringComparer.Ordinal)),
        ];
        await Assert.That(DeltaIds.All.Contains("queue-pending")).IsFalse();
        HashSet<string> matrix = ParityMatrixDeltaIds();
        await Assert.That(DeltaIds.All.Except(matrix)).IsEmpty()
            .Because("every fixture-relevant delta must be documented in docs/design/parity-matrix.md");
        foreach ((string name, FrozenSet<string> ids) in registries)
        {
            ct.ThrowIfCancellationRequested();
            await Assert.That(ids.Contains("queue-pending")).IsFalse().Because(name);
            await Assert.That(ids.Except(DeltaIds.All)).IsEmpty().Because(name);
        }
    }

    private static HashSet<string> ParityMatrixDeltaIds()
    {
        string path = Path.Combine(OracleProvenanceTests.FindRepoRoot(), "docs", "design", "parity-matrix.md");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        bool inTable = false;
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inTable = line.StartsWith("## Intentional behavior deltas", StringComparison.Ordinal);
                continue;
            }

            if (!inTable || !line.StartsWith("| `", StringComparison.Ordinal))
            {
                continue;
            }

            int close = line.IndexOf('`', 3);
            if (close > 3)
            {
                ids.Add(line[3..close]);
            }
        }

        return ids;
    }
}
