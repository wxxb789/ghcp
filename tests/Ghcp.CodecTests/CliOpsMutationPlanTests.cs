using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CliOpsMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task MutationPlanNamesOneProofAndUniqueSourceLinePerMutation(CancellationToken ct)
    {
        string probes = Path.Combine(CliOpsProvenanceTests.EvidenceDirectory(), "probes");
        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(probes, "mutation-plan.json"), ct));
        string[] expectedIds = ["d01", "d02", "d03", "d04", "s01", "s02", "s03", "s04", "s05", "f01", "f02", "f03", "f04"];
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
            string proof = row.GetProperty("test").GetString()!;
            string[] names = proof.Split('.');
            await Assert.That(names.Length == 4 && names[0] == "Ghcp" && names[1] is "CodecTests" or "HostTests"
                && IsIdentifier(names[2]) && IsIdentifier(names[3]))
                .IsTrue().Because($"{id} needs a fully qualified proof test: {proof}");
        }

        await Assert.That(ids.SetEquals(expectedIds)).IsTrue();
    }

    private static bool IsIdentifier(string name) => name.Length != 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.All(static character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
