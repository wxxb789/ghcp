using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0020 goal artifacts, fixture roots and pinned browser-case contract.</summary>
internal static class DashboardM365PanelEvidence
{
    internal const string Goal = "0020-m365-dashboard-panel";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string BaseCommit = "b8adc37e";
    internal const string EvidenceRoot = "docs/evidence/" + Goal;
    internal const string Probes = EvidenceRoot + "/probes";
    internal const string Mutations = EvidenceRoot + "/mutations";
    internal const string GoalFile = "goals/" + Goal + ".md";
    internal const string EvidenceFile = "docs/evidence/" + Goal + ".md";
    internal const string FixturesRoot = "tests/Ghcp.CodecTests/Fixtures";
    internal const string FixtureRoot = FixturesRoot + "/DashboardM365Panel";
    internal const string GeneratedTypeScript = "ui/src/lib/contract.generated.ts";
    internal const string Harness = ".harness/UiE2e.fs";
    internal const string Report = "artifacts/ui-e2e/results.json";
    internal const string ScreenshotRoot = "artifacts/ui-e2e/screenshots";

    internal static readonly string[] Cases = ["accounts-m365-panel"];

    internal static readonly string[] Themes = ["dark", "light"];

    internal static readonly string[] Screenshots =
    [
        "accounts-m365-dark.png",
        "accounts-m365-light.png",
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
        // The shared report carries every goal's screenshots; this goal requires its own files in it.
        await Assert.That(Screenshots.All(name => produced.Contains(name, StringComparer.Ordinal))).IsTrue().Because(string.Join(", ", produced));
        foreach (string name in Screenshots)
        {
            ct.ThrowIfCancellationRequested();
            JsonElement row = rows.Single(item => Path.GetFileName(item.GetProperty("path").GetString()!) == name);
            string path = Path.Combine(directory, name);
            await Assert.That(File.Exists(path)).IsTrue().Because(name);
            await Assert.That(new FileInfo(path).Length).IsEqualTo(row.GetProperty("bytes").GetInt64()).Because(name);
            await Assert.That(Sha256(path)).IsEqualTo(row.GetProperty("sha256").GetString()).Because(name);
        }
    }
}
