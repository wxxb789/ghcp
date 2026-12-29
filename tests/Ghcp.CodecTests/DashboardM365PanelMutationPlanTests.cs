using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardM365PanelMutationPlanTests
{
    private static readonly string[] PinnedLabels =
    [
        "m365 auto-probe once",
        "m365 target registered",
        "m365 backend shown without reload",
        "m365 custom endpoint rejected",
        "m365 target removed",
    ];

    [Test]
    public async Task MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs(CancellationToken ct)
    {
        using JsonDocument plan = await DashboardM365PanelEvidence.ReadAsync(
            DashboardM365PanelEvidence.EvidencePath("probes", "mutation-plan.json"), ct);
        using JsonDocument proofs = await DashboardM365PanelEvidence.ReadAsync(
            DashboardM365PanelEvidence.FixturePath("mutation-proofs.json"), ct);
        using JsonDocument cases = await DashboardM365PanelEvidence.ReadAsync(
            DashboardM365PanelEvidence.FixturePath("e2e-cases.json"), ct);
        string root = DashboardM365PanelEvidence.Root();

        await Assert.That(plan.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(2);
        await Assert.That(proofs.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(2);
        string test = proofs.RootElement.GetProperty("test").GetString()!;
        await Assert.That(test).IsEqualTo($"{typeof(DashboardM365PanelMutationPlanTests).FullName}.{nameof(MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs)}");
        string[] browserCases = [.. cases.RootElement.GetProperty("cases").EnumerateArray().Select(row => row.GetString()!)];
        JsonElement[] mutations = [.. proofs.RootElement.GetProperty("mutations").EnumerateArray()];
        JsonElement[] entries = [.. plan.RootElement.GetProperty("entries").EnumerateArray()];
        await Assert.That(mutations.Length).IsEqualTo(5);
        await Assert.That(entries.Length).IsEqualTo(mutations.Length);

        var labels = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var locations = new HashSet<(string File, int Line)>();
        for (int index = 0; index < entries.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            JsonElement entry = entries[index];
            JsonElement mutation = mutations[index];
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(ids.Add(id)).IsTrue().Because($"duplicate {id}");
            await Assert.That(mutation.GetProperty("id").GetString()).IsEqualTo(id).Because(id);
            // The evidence row cites a TRX class the count thresholds cover; the harness proof is the
            // fixture's `proof` and the browser log's cited case.
            await Assert.That(entry.GetProperty("test").GetString()).IsEqualTo(test).Because(id);
            foreach (string field in new[] { "red", "green", "result" })
            {
                await Assert.That(entry.GetProperty(field).GetString()).IsEqualTo("not run").Because($"{id} {field}");
            }

            string file = entry.GetProperty("file").GetString()!;
            int line = entry.GetProperty("line").GetInt32();
            await Assert.That(file.StartsWith("ui/", StringComparison.Ordinal)).IsTrue().Because(id);
            string absolute = Path.GetFullPath(file, root);
            await Assert.That(Path.GetRelativePath(root, absolute).Replace('\\', '/')).IsEqualTo(file).Because(id);
            await Assert.That(File.Exists(absolute)).IsTrue().Because(file);
            await Assert.That(line).IsGreaterThan(0).Because(id);
            await Assert.That(File.ReadLines(absolute).Take(line).Count()).IsEqualTo(line).Because($"{id}: {file}:{line}");
            await Assert.That(locations.Add((file, line))).IsTrue().Because($"duplicate location for {id}");
            await Assert.That(entry.GetProperty("mutation").GetString()).IsNotEmpty().Because(id);

            string label = entry.GetProperty("label").GetString()!;
            await Assert.That(labels.Add(label)).IsTrue().Because($"duplicate label {label}");
            await Assert.That(mutation.GetProperty("detailSubstring").GetString()).IsEqualTo(label).Because(id);

            string proof = mutation.GetProperty("proof").GetString()!;
            await Assert.That(proof.StartsWith("harness:", StringComparison.Ordinal)).IsTrue().Because(id);
            await Assert.That(browserCases.Contains(proof["harness:".Length..])).IsTrue().Because(id);

            string red = DashboardM365PanelEvidence.EvidencePath("mutations", id + ".red.json");
            string green = DashboardM365PanelEvidence.EvidencePath("mutations", id + ".green.json");
            if (!File.Exists(red))
            {
                await Assert.That(File.Exists(green)).IsFalse().Because($"{id} has a green log without a red log");
                continue;
            }

            string caseName = proof["harness:".Length..];
            await AssertHarnessLogAsync(red, caseName, label, failed: true, ct);
            await AssertHarnessLogAsync(green, caseName, label, failed: false, ct);
        }

        await Assert.That(labels.SetEquals(PinnedLabels)).IsTrue();
    }

    /// <summary>Reads one `ui-e2e --json` log; returns the cited case's detail so red signatures can be compared.</summary>
    private static async Task<string?> AssertHarnessLogAsync(string path, string caseName, string label, bool failed, CancellationToken ct)
    {
        await Assert.That(File.Exists(path)).IsTrue().Because(path);
        using JsonDocument document = await DashboardM365PanelEvidence.ReadAsync(path, ct);
        await Assert.That(document.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(1).Because(path);
        JsonElement[] cases = [.. document.RootElement.GetProperty("cases").EnumerateArray()];
        JsonElement cited = cases.Single(row => row.GetProperty("name").GetString() == caseName);
        await Assert.That(cited.GetProperty("passed").GetBoolean()).IsEqualTo(!failed).Because(path);
        foreach (JsonElement other in cases.Where(row => row.GetProperty("name").GetString() != caseName))
        {
            string otherName = other.GetProperty("name").GetString() ?? "";
            await Assert.That(other.GetProperty("passed").GetBoolean()).IsTrue().Because(path + " " + otherName);
        }

        string detail = cited.GetProperty("detail").GetString() ?? "";
        if (failed)
        {
            await Assert.That(detail).Contains(label).Because(path);
            foreach (string otherLabel in PinnedLabels.Where(candidate => candidate != label))
            {
                await Assert.That(detail.Contains(otherLabel, StringComparison.Ordinal))
                    .IsFalse().Because($"{path} must carry only its own label");
            }
        }
        else
        {
            await Assert.That(detail).IsEmpty().Because(path);
        }

        return detail;
    }
}
