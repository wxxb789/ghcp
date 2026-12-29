using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardConfigureProvenanceTests
{
    [Test]
    public async Task FixturesProbesAndGeneratorInputsArePinned(CancellationToken ct)
    {
        string root = DashboardConfigureEvidence.Root();
        static IEnumerable<string> Relative(string root, IEnumerable<string> files) =>
            files.Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));

        await AssertManifestAsync("fixtures.manifest.json", Relative(root, Directory.EnumerateFiles(
            Path.Combine(root, DashboardConfigureEvidence.FixtureRoot), "*", SearchOption.AllDirectories)), ct);
        string probes = Path.Combine(root, DashboardConfigureEvidence.Probes);
        await AssertManifestAsync("probes.manifest.json", Relative(root, Directory.EnumerateFiles(probes).Where(path =>
            !path.EndsWith(".manifest.json", StringComparison.Ordinal) && !path.EndsWith(".out.txt", StringComparison.Ordinal))), ct);

        foreach (string probe in new[] { "parse-configure-tables", "parse-mutation-plan", "check-generators" })
        {
            using JsonDocument manifest = await DashboardConfigureEvidence.ReadAsync(
                DashboardConfigureEvidence.EvidencePath("probes", probe + ".manifest.json"), ct);
            JsonElement entry = manifest.RootElement;
            await Assert.That(entry.GetProperty("ghcProxyCommit").GetString()).IsEqualTo(DashboardConfigureEvidence.PinnedCommit).Because(probe);
            await Assert.That(entry.GetProperty("ghcProxyClean").GetBoolean()).IsTrue().Because(probe);
            string?[] inputs = [.. entry.GetProperty("inputs").EnumerateArray().Select(item => item.GetString())];
            await Assert.That(inputs.SequenceEqual([DashboardConfigureEvidence.GoalFile, DashboardConfigureEvidence.EvidenceFile]))
                .IsTrue().Because(probe);
        }
    }

    [Test]
    public async Task BrowserCasesThemesContractsAndArtifactsAgree(CancellationToken ct)
    {
        string root = DashboardConfigureEvidence.Root();
        using JsonDocument cases = await DashboardConfigureEvidence.ReadAsync(DashboardConfigureEvidence.FixturePath("e2e-cases.json"), ct);
        JsonElement fixture = cases.RootElement;
        await Assert.That(fixture.GetProperty("schema").GetInt32()).IsEqualTo(1);
        await Assert.That(Strings(fixture.GetProperty("cases")).SequenceEqual(DashboardConfigureEvidence.Cases, StringComparer.Ordinal)).IsTrue();
        await Assert.That(Strings(fixture.GetProperty("themes")).SequenceEqual(DashboardConfigureEvidence.Themes, StringComparer.Ordinal)).IsTrue();
        await Assert.That(Strings(fixture.GetProperty("screenshots")).SequenceEqual(DashboardConfigureEvidence.Screenshots, StringComparer.Ordinal)).IsTrue();

        string[] lines = await File.ReadAllLinesAsync(Path.Combine(root, DashboardConfigureEvidence.GeneratedTypeScript), ct);
        await Assert.That(lines.Contains("export interface DashboardAccountAuthenticationResponse {", StringComparer.Ordinal)).IsTrue();
        await Assert.That(lines.Contains("export interface DashboardModelsResponse {", StringComparer.Ordinal)).IsTrue();
        await Assert.That(lines.Contains("export interface BehaviorResponse {", StringComparer.Ordinal)).IsTrue();
        await Assert.That(lines.Count(line => line == "export type DashboardQuota = DashboardOverviewResponse['quota']")).IsEqualTo(1);

        using JsonDocument baseRed = await DashboardConfigureEvidence.ReadAsync(
            DashboardConfigureEvidence.EvidencePath("base-red.json"), ct);
        await Assert.That(baseRed.RootElement.GetProperty("baseCommit").GetString()).IsEqualTo(DashboardConfigureEvidence.BaseCommit);
        JsonElement[] commands = [.. baseRed.RootElement.GetProperty("commands").EnumerateArray()];
        await Assert.That(commands.Length).IsEqualTo(3);
        await Assert.That(commands.All(row => row.GetProperty("exitCode").GetInt32() != 0)).IsTrue();

        // The harness writes this pair locally; CI uploads the same files as artifacts. Their absence
        // is a plan entry (no browser run yet), not a provenance failure.
        string report = Path.Combine(root, DashboardConfigureEvidence.Report);
        if (File.Exists(report))
            await AssertPublishedReportAsync(report, Path.Combine(root, DashboardConfigureEvidence.ScreenshotRoot), ct);
    }

    private static async Task AssertPublishedReportAsync(string path, string screenshots, CancellationToken ct)
    {
        using JsonDocument document = await DashboardConfigureEvidence.ReadAsync(path, ct);
        JsonElement report = document.RootElement;
        await Assert.That(report.GetProperty("schema").GetInt32()).IsEqualTo(1).Because(path);
        await Assert.That(report.GetProperty("ok").GetBoolean()).IsTrue().Because(path);
        JsonElement[] rows = [.. report.GetProperty("cases").EnumerateArray()];
        string[] produced = [.. rows.Select(row => row.GetProperty("name").GetString()!)];
        // A later goal may grow the shared report; this goal requires its own cases in it.
        await Assert.That(DashboardConfigureEvidence.Cases.All(name => produced.Contains(name, StringComparer.Ordinal)))
            .IsTrue().Because(path + ": " + string.Join(", ", produced));
        foreach (JsonElement row in rows)
        {
            string name = row.GetProperty("name").GetString() ?? "";
            await Assert.That(row.GetProperty("passed").GetBoolean()).IsTrue().Because(name);
            JsonElement themes = row.GetProperty("themes");
            foreach (string theme in DashboardConfigureEvidence.Themes)
                await Assert.That(themes.GetProperty(theme).GetBoolean()).IsTrue().Because($"{name} {theme}");
        }

        await DashboardConfigureEvidence.AssertScreenshotsAsync(report.GetProperty("screenshots"), screenshots, ct);
    }

    private static IEnumerable<string> Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()!);

    private static async Task AssertManifestAsync(string manifest, IEnumerable<string> paths, CancellationToken ct)
    {
        using JsonDocument document = await DashboardConfigureEvidence.ReadAsync(DashboardConfigureEvidence.EvidencePath(manifest), ct);
        JsonElement files = document.RootElement.GetProperty("files");
        string?[] claimed = [.. files.EnumerateArray().Select(row => row.GetProperty("path").GetString())];
        await Assert.That(claimed.Order(StringComparer.Ordinal).SequenceEqual(paths.Order(StringComparer.Ordinal))).IsTrue().Because(manifest);
        string root = DashboardConfigureEvidence.Root();
        foreach (JsonElement file in files.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string path = file.GetProperty("path").GetString()!;
            await Assert.That(DashboardConfigureEvidence.Sha256(Path.Combine(root, path)))
                .IsEqualTo(file.GetProperty("sha256").GetString()).Because($"{manifest}: {path}");
        }
    }
}
