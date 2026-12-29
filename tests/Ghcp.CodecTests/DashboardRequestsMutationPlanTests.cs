using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardRequestsMutationPlanTests
{
    private static readonly string[] PinnedLabels =
    [
        "query narrows rows",
        "error summary callout",
        "failed filter shows only failed rows",
    ];

    [Test]
    public async Task MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs(CancellationToken ct)
    {
        using JsonDocument plan = await DashboardRequestsEvidence.ReadAsync(
            DashboardRequestsEvidence.EvidencePath("probes", "mutation-plan.json"), ct);
        using JsonDocument proofs = await DashboardRequestsEvidence.ReadAsync(
            DashboardRequestsEvidence.FixturePath("mutation-proofs.json"), ct);
        string root = DashboardRequestsEvidence.Root();

        await Assert.That(plan.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(2);
        await Assert.That(proofs.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(2);
        await Assert.That(proofs.RootElement.GetProperty("proof").GetString()).IsEqualTo(DashboardRequestsEvidence.Proof);
        string test = proofs.RootElement.GetProperty("test").GetString()!;
        await Assert.That(test).IsEqualTo($"{typeof(DashboardRequestsMutationPlanTests).FullName}.{nameof(MutationsNameUiCoordinatesDistinctLabelsAndUncommittedProofs)}");
        JsonElement[] mutations = [.. proofs.RootElement.GetProperty("mutations").EnumerateArray()];
        JsonElement[] entries = [.. plan.RootElement.GetProperty("entries").EnumerateArray()];
        await Assert.That(mutations.Length).IsEqualTo(3);
        await Assert.That(entries.Length).IsEqualTo(mutations.Length);

        var labels = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var redDetails = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < entries.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            JsonElement entry = entries[index];
            JsonElement mutation = mutations[index];
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(ids.Add(id)).IsTrue().Because($"duplicate {id}");
            await Assert.That(mutation.GetProperty("id").GetString()).IsEqualTo(id).Because(id);
            // The evidence row must cite a TRX class the count thresholds cover; the harness proof is
            // the fixture's `proof` and the log's cited case.
            await Assert.That(entry.GetProperty("test").GetString()).IsEqualTo(test).Because(id);
            foreach (string field in new[] { "red", "green", "result" })
            {
                await Assert.That(entry.GetProperty(field).GetString()).IsEqualTo("not run").Because($"{id} {field}");
            }

            string file = entry.GetProperty("file").GetString()!;
            await Assert.That(file.StartsWith("ui/", StringComparison.Ordinal)).IsTrue().Because(id);
            await Assert.That(mutation.GetProperty("file").GetString()).IsEqualTo(file).Because(id);
            string absolute = Path.GetFullPath(file, root);
            await Assert.That(Path.GetRelativePath(root, absolute).Replace('\\', '/')).IsEqualTo(file).Because(id);
            await Assert.That(File.Exists(absolute)).IsTrue().Because(file);
            int line = entry.GetProperty("line").GetInt32();
            await Assert.That(line).IsGreaterThan(0).Because(id);
            await Assert.That(File.ReadLines(absolute).Take(line).Count()).IsEqualTo(line).Because($"{id}: {file}:{line}");
            await Assert.That(entry.GetProperty("mutation").GetString()).IsNotEmpty().Because(id);

            string label = mutation.GetProperty("detailSubstring").GetString()!;
            await Assert.That(labels.Add(label)).IsTrue().Because($"duplicate label {label}");
            await Assert.That(label).IsNotEmpty().Because(id);

            string red = DashboardRequestsEvidence.EvidencePath("mutations", id + ".red.json");
            string green = DashboardRequestsEvidence.EvidencePath("mutations", id + ".green.json");
            if (!File.Exists(red))
            {
                await Assert.That(File.Exists(green)).IsFalse().Because($"{id} has a green log without a red log");
                continue;
            }

            string? detail = await AssertHarnessLogAsync(red, label, failed: true, ct);
            await AssertHarnessLogAsync(green, label, failed: false, ct);
            redDetails[id] = detail!;
        }

        if (redDetails.Count == mutations.Length)
        {
            await Assert.That(redDetails.Values.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(mutations.Length)
                .Because("each red run carries its own pinned assertion label");
        }
    }

    /// <summary>Reads one `ui-e2e --json` log; returns the cited case's detail so red signatures can be compared.</summary>
    private static async Task<string?> AssertHarnessLogAsync(string path, string label, bool failed, CancellationToken ct)
    {
        await Assert.That(File.Exists(path)).IsTrue().Because(path);
        using JsonDocument document = await DashboardRequestsEvidence.ReadAsync(path, ct);
        await Assert.That(document.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(1).Because(path);
        JsonElement[] cases = [.. document.RootElement.GetProperty("cases").EnumerateArray()];
        JsonElement cited = cases.Single(row => row.GetProperty("name").GetString() == DashboardRequestsEvidence.HarnessCase);
        await Assert.That(cited.GetProperty("passed").GetBoolean()).IsEqualTo(!failed).Because(path);
        foreach (JsonElement other in cases.Where(row => row.GetProperty("name").GetString() != DashboardRequestsEvidence.HarnessCase))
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
