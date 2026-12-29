using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardRequestsProvenanceTests
{
    [Test]
    public async Task FixturesProbesAndHarnessOutputsArePinned(CancellationToken ct)
    {
        string root = DashboardRequestsEvidence.Root();
        static IEnumerable<string> Relative(string root, IEnumerable<string> files) =>
            files.Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));

        await AssertManifestAsync("fixtures.manifest.json", Relative(root, Directory.EnumerateFiles(
            Path.Combine(root, DashboardRequestsEvidence.FixtureRoot), "*", SearchOption.AllDirectories)), ct);
        string probes = Path.Combine(root, DashboardRequestsEvidence.Probes);
        await AssertManifestAsync("probes.manifest.json", Relative(root, Directory.EnumerateFiles(probes).Where(path =>
            !path.EndsWith(".manifest.json", StringComparison.Ordinal) && !path.EndsWith(".out.txt", StringComparison.Ordinal))), ct);

        foreach (string probe in new[] { "parse-requests-tables", "parse-mutation-plan", "check-generators" })
        {
            using JsonDocument manifest = await DashboardRequestsEvidence.ReadAsync(
                DashboardRequestsEvidence.EvidencePath("probes", probe + ".manifest.json"), ct);
            JsonElement entry = manifest.RootElement;
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString()).IsEqualTo(DashboardRequestsEvidence.PinnedCommit).Because(probe);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(probe);
            string?[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(item => item.GetString())];
            await Assert.That(inputs.SequenceEqual([DashboardRequestsEvidence.GoalFile, DashboardRequestsEvidence.EvidenceFile]))
                .IsTrue().Because(probe);
        }
    }

    [Test]
    public async Task BrowserCasesThemesContractsAndArtifactsAgree(CancellationToken ct)
    {
        string root = DashboardRequestsEvidence.Root();
        using JsonDocument cases = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.FixturePath("e2e-cases.json"), ct);
        JsonElement fixture = cases.RootElement;
        await Assert.That(fixture.GetProperty("schema").GetInt32()).IsEqualTo(1);
        await Assert.That(Strings(fixture.GetProperty("cases")).SequenceEqual(DashboardRequestsEvidence.Cases, StringComparer.Ordinal)).IsTrue();
        await Assert.That(Strings(fixture.GetProperty("themes")).SequenceEqual(DashboardRequestsEvidence.Themes, StringComparer.Ordinal)).IsTrue();
        await Assert.That(Strings(fixture.GetProperty("screenshots")).SequenceEqual(DashboardRequestsEvidence.Screenshots, StringComparer.Ordinal)).IsTrue();

        string types = Path.Combine(root, DashboardRequestsEvidence.GeneratedTypeScript);
        string[] lines = await File.ReadAllLinesAsync(types, ct);
        await Assert.That(lines.Contains("export interface RequestsResponse {", StringComparer.Ordinal)).IsTrue();
        await Assert.That(lines.Count(line => line == "export type ObservedRequest = RequestsResponse['active'][number]")).IsEqualTo(1);
        using JsonDocument schema = await DashboardRequestsEvidence.ReadAsync(Path.Combine(root, DashboardRequestsEvidence.RequestsSchema), ct);
        await Assert.That(schema.RootElement.GetProperty("title").GetString()).IsEqualTo("dashboard-requests.schema");

        // The harness writes this pair locally; CI uploads the same files as artifacts. Their absence
        // is a plan entry (no browser run yet), not a provenance failure.
        string report = Path.Combine(root, DashboardRequestsEvidence.Report);
        if (File.Exists(report))
        {
            string screenshots = Path.Combine(root, DashboardRequestsEvidence.ScreenshotRoot);
            await AssertPublishedReportAsync(report, screenshots, ct);
        }

        string ciReport = DashboardRequestsEvidence.EvidencePath("e2e-results.json");
        if (File.Exists(ciReport))
        {
            await AssertPublishedReportAsync(ciReport, Path.Combine(root, DashboardRequestsEvidence.ScreenshotRoot), ct);
        }
    }

    private static async Task AssertPublishedReportAsync(string path, string screenshots, CancellationToken ct)
    {
        using JsonDocument document = await DashboardRequestsEvidence.ReadAsync(path, ct);
        JsonElement report = document.RootElement;
        await Assert.That(report.GetProperty("schema").GetInt32()).IsEqualTo(1).Because(path);
        await Assert.That(report.GetProperty("ok").GetBoolean()).IsTrue().Because(path);
        JsonElement[] rows = [.. report.GetProperty("cases").EnumerateArray()];
        // A shared harness report can grow with later goals' cases; 0017b requires its own three to be
        // present, passing in both themes, and leaves extra cases to their goals' tests.
        foreach (string name in DashboardRequestsEvidence.Cases)
        {
            JsonElement[] matching = [.. rows.Where(row => row.GetProperty("name").GetString() == name)];
            await Assert.That(matching.Length).IsEqualTo(1).Because($"{path}: {name}");
            await Assert.That(matching[0].GetProperty("passed").GetBoolean()).IsTrue().Because(name);
            JsonElement themes = matching[0].GetProperty("themes");
            foreach (string theme in DashboardRequestsEvidence.Themes)
            {
                await Assert.That(themes.GetProperty(theme).GetBoolean()).IsTrue().Because($"{name} {theme}");
            }
        }

        await DashboardRequestsEvidence.AssertScreenshotsAsync(report.GetProperty("screenshots"), screenshots, ct);
    }

    private static IEnumerable<string> Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()!);

    private static async Task AssertManifestAsync(string manifest, IEnumerable<string> paths, CancellationToken ct)
    {
        using JsonDocument document = await DashboardRequestsEvidence.ReadAsync(DashboardRequestsEvidence.EvidencePath(manifest), ct);
        JsonElement files = document.RootElement.GetProperty("files");
        string?[] claimed = [.. files.EnumerateArray().Select(row => row.GetProperty("path").GetString())];
        await Assert.That(claimed.Order(StringComparer.Ordinal).SequenceEqual(paths.Order(StringComparer.Ordinal))).IsTrue().Because(manifest);
        string root = DashboardRequestsEvidence.Root();
        foreach (JsonElement file in files.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string path = file.GetProperty("path").GetString()!;
            await Assert.That(DashboardRequestsEvidence.Sha256(Path.Combine(root, path)))
                .IsEqualTo(file.GetProperty("sha256").GetString()).Because($"{manifest}: {path}");
        }
    }
}
