using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0018 goal artifacts, fixture roots and pinned browser-case contract.</summary>
internal static class DashboardConfigureEvidence
{
    internal const string Goal = "0018-dashboard-ui-configure-views";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string BaseCommit = "b3eb8a9e";
    internal const string EvidenceRoot = "docs/evidence/" + Goal;
    internal const string Probes = EvidenceRoot + "/probes";
    internal const string Mutations = EvidenceRoot + "/mutations";
    internal const string GoalFile = "goals/" + Goal + ".md";
    internal const string EvidenceFile = "docs/evidence/" + Goal + ".md";
    internal const string FixturesRoot = "tests/Ghcp.CodecTests/Fixtures";
    internal const string FixtureRoot = FixturesRoot + "/DashboardConfigure";
    internal const string GeneratedTypeScript = "ui/src/lib/contract.generated.ts";
    internal const string Harness = ".harness/UiE2e.fs";
    internal const string Report = "artifacts/ui-e2e/results.json";
    internal const string ScreenshotRoot = "artifacts/ui-e2e/screenshots";

    internal static readonly string[] Cases =
    [
        "theme-persisted-no-flash",
        "overview-live-counts",
        "requests-filters-detail",
        "accounts-add-default-remove",
        "models-target-picker",
        "behavior-effect-counters",
    ];

    internal static readonly string[] Themes = ["dark", "light"];

    internal static readonly string[] Screenshots =
    [
        "overview-dark.png",
        "overview-light.png",
        "requests-dark.png",
        "requests-light.png",
        "accounts-dark.png",
        "accounts-light.png",
        "models-dark.png",
        "models-light.png",
        "behavior-dark.png",
        "behavior-light.png",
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
        string[] produced = [.. rows.Select(row => Path.GetFileName(row.GetProperty("path").GetString()!))];
        // A later goal may grow the shared report; this goal requires its own screenshots in it.
        await Assert.That(Screenshots.All(name => produced.Contains(name, StringComparer.Ordinal))).IsTrue().Because(string.Join(", ", produced));
        foreach (JsonElement row in rows)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(row.GetProperty("path").GetString()!);
            string path = Path.Combine(directory, name);
            await Assert.That(File.Exists(path)).IsTrue().Because(name);
            await Assert.That(new FileInfo(path).Length).IsEqualTo(row.GetProperty("bytes").GetInt64()).Because(name);
            await Assert.That(Sha256(path)).IsEqualTo(row.GetProperty("sha256").GetString()).Because(name);
        }
    }
}
