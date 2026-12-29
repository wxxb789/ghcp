using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CliReleaseMutationPlanTests
{
    private static readonly string[] ExpectedIds =
        ["c01", "c02", "c03", "c04", "c05", "c06", "c07", "r01", "r02", "r03"];

    private static readonly HashSet<string> HarnessCases =
        new(StringComparer.Ordinal) { "release-assets.archive", "release-assets.checksums" };

    [Test, Timeout(10_000)]
    public async Task MutationPlanNamesOneProofAndUniqueSourceLinePerMutation(CancellationToken ct)
    {
        string probes = Path.Combine(CliReleaseProvenanceTests.EvidenceDirectory(), "probes");
        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(probes, "mutation-plan.json"), ct));
        string[] expectedIds = ExpectedIds;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var locations = new HashSet<(string Path, int Line)>();

        await Assert.That(File.Exists(Path.Combine(probes, "parse-mutation-plan.ts"))).IsTrue();
        await Assert.That(plan.RootElement.GetArrayLength()).IsEqualTo(expectedIds.Length);
        foreach (JsonElement row in plan.RootElement.EnumerateArray())
        {
            string id = row.GetProperty("id").GetString()!;
            ids.Add(id);
            string path = row.GetProperty("path").GetString()!;
            int line = row.GetProperty("line").GetInt32();
            await Assert.That(string.IsNullOrWhiteSpace(path)).IsFalse().Because(id);
            await Assert.That(line).IsGreaterThan(0).Because(id);
            await Assert.That(locations.Add((path, line))).IsTrue().Because($"duplicate location for {id}: {path}:{line}");
            await Assert.That(string.IsNullOrWhiteSpace(row.GetProperty("mutation").GetString())).IsFalse().Because(id);
            string recorded = row.GetProperty("lineText").GetString()!;
            string actual = File.ReadAllLines(Path.Combine(CliReleaseProvenanceTests.RepositoryRoot(), path))[line - 1].Trim();
            await Assert.That(actual).IsEqualTo(recorded).Because($"{id} coordinate moved: {path}:{line}");
            string proof = row.GetProperty("test").GetString()!;
            if (proof.StartsWith("harness:", StringComparison.Ordinal))
            {
                await Assert.That(HarnessCases.Contains(proof["harness:".Length..])).IsTrue()
                    .Because($"{id} cites a registered self-test case: {proof}");
            }
            else
            {
                string[] names = proof.Split('.');
                await Assert.That(names.Length == 4 && names[0] == "Ghcp" && names[1] is "CodecTests" or "HostTests"
                    && IsIdentifier(names[2]) && IsIdentifier(names[3]))
                    .IsTrue().Because($"{id} needs a fully qualified proof test: {proof}");
            }

            string descriptor = Path.Combine(
                CliReleaseProvenanceTests.EvidenceDirectory(), "mutations", id + ".json");
            if (File.Exists(descriptor))
            {
                using JsonDocument contents = JsonDocument.Parse(await File.ReadAllBytesAsync(descriptor, ct));
                await Assert.That(contents.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(2).Because(id);
                foreach (string color in new[] { "red", "green" })
                {
                    string log = Path.Combine(
                        CliReleaseProvenanceTests.EvidenceDirectory(), "mutations", $"{id}.{color}.{(proof.StartsWith("harness:", StringComparison.Ordinal) ? "json" : "trx")}");
                    await Assert.That(File.Exists(log)).IsTrue().Because($"{id} {color} log");
                }
            }
        }

        await Assert.That(ids.SetEquals(expectedIds)).IsTrue();
    }

    private static bool IsIdentifier(string name) => name.Length != 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.All(static character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
