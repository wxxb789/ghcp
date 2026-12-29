using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0017a goal artifacts, fixture roots and pinned reference commit.</summary>
internal static class DashboardShellEvidence
{
    internal const string Goal = "0017a-dashboard-ui-shell-overview";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string EvidenceRoot = "docs/evidence/" + Goal;
    internal const string Probes = EvidenceRoot + "/probes";
    internal const string Mutations = "docs/evidence/" + Goal + "/mutations";
    internal const string GoalFile = "goals/" + Goal + ".md";
    internal const string EvidenceFile = "docs/evidence/" + Goal + ".md";
    internal const string FixturesRoot = "tests/Ghcp.CodecTests/Fixtures";
    internal const string FixtureRoot = FixturesRoot + "/DashboardShell";
    internal const string GeneratedTypeScript = "ui/src/lib/contract.generated.ts";
    internal const string SchemaRoot = "contract/dashboard";

    internal static readonly (string Stem, string RootInterface)[] SchemaTypes =
    [
        ("dashboard-account-authentication", "DashboardAccountAuthenticationResponse"),
        ("dashboard-account-routing", "DashboardRoutingSummaryResponse"),
        ("dashboard-accounts", "DashboardAccountsResponse"),
        ("dashboard-behavior", "BehaviorResponse"),
        ("dashboard-envelope", "DashboardEnvelope"),
        ("dashboard-error", "DashboardErrorBody"),
        ("dashboard-metadata-refresh", "MetadataRefreshResponse"),
        ("dashboard-m365", "DashboardM365Response"),
        ("dashboard-models", "DashboardModelsResponse"),
        ("dashboard-overview", "DashboardOverviewResponse"),
        ("dashboard-requests", "RequestsResponse"),
    ];

    internal static readonly string[] SmokeChecks =
    [
        "Goal 0017a dashboard UI shell and assets",
        "Goal 0017a dashboard access guard on shell and assets",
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

    internal static async Task<bool> HostProofExistsAsync(string name, string method, CancellationToken ct)
    {
        // The Codec test runner is AOT; it cannot load the separate JIT-only Host test assembly.
        string path = Path.Combine(Root(), "tests", "Ghcp.HostTests", name + ".cs");
        if (!File.Exists(path))
        {
            return false;
        }

        string[] lines = await File.ReadAllLinesAsync(path, ct);
        return lines.Contains("namespace Ghcp.HostTests;", StringComparer.Ordinal)
            && lines.Contains($"public sealed class {name}", StringComparer.Ordinal)
            && lines.Any(line => line.TrimStart() == $"public async Task {method}(CancellationToken ct)");
    }

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
