using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0017b goal artifacts, fixture roots and pinned browser-case contract.</summary>
internal static class DashboardRequestsEvidence
{
    internal const string Goal = "0017b-dashboard-ui-requests-e2e";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string EvidenceRoot = "docs/evidence/" + Goal;
    internal const string Probes = EvidenceRoot + "/probes";
    internal const string Mutations = EvidenceRoot + "/mutations";
    internal const string GoalFile = "goals/" + Goal + ".md";
    internal const string EvidenceFile = "docs/evidence/" + Goal + ".md";
    internal const string FixturesRoot = "tests/Ghcp.CodecTests/Fixtures";
    internal const string FixtureRoot = FixturesRoot + "/DashboardRequests";
    internal const string GeneratedTypeScript = "ui/src/lib/contract.generated.ts";
    internal const string RequestsSchema = "contract/dashboard/dashboard-requests.schema.json";
    internal const string Proof = "harness:requests-filters-detail";
    internal const string HarnessCase = "requests-filters-detail";
    internal const string Report = "artifacts/ui-e2e/results.json";
    internal const string ScreenshotRoot = "artifacts/ui-e2e/screenshots";

    internal static readonly string[] Cases =
    [
        "theme-persisted-no-flash",
        "overview-live-counts",
        "requests-filters-detail",
    ];

    internal static readonly string[] Themes = ["dark", "light"];

    internal static readonly string[] Screenshots =
    [
        "overview-dark.png",
        "overview-light.png",
        "requests-dark.png",
        "requests-light.png",
    ];

    internal static string Root()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found above the test output.");
    }

    internal static string EvidencePath(params string[] parts) =>
        Path.Combine([Root(), "docs", "evidence", Goal, .. parts]);

    internal static string FixturePath(string relative) =>
        Path.Combine(Root(), FixtureRoot, relative.Replace('/', Path.DirectorySeparatorChar));

    internal static async Task<JsonDocument> ReadAsync(string path, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static async Task AssertScreenshotsAsync(JsonElement screenshots, string directory, CancellationToken ct)
    {
        JsonElement[] rows = [.. screenshots.EnumerateArray()];
        // The report may carry later goals' screenshots too: 0017b only requires its own four.
        foreach (string name in Screenshots)
        {
            ct.ThrowIfCancellationRequested();
            JsonElement[] matching = [.. rows.Where(row => Path.GetFileName(row.GetProperty("path").GetString()!) == name)];
            await Assert.That(matching.Length).IsEqualTo(1).Because(name);
            JsonElement row = matching[0];
            string path = Path.Combine(directory, name);
            await Assert.That(File.Exists(path)).IsTrue().Because(name);
            await Assert.That(new FileInfo(path).Length).IsEqualTo(row.GetProperty("bytes").GetInt64()).Because(name);
            await Assert.That(Sha256(path)).IsEqualTo(row.GetProperty("sha256").GetString()).Because(name);
        }
    }
}
