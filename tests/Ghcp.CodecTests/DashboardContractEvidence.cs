using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0016c evidence tree, fixture roots, schema snapshots and pinned commit.</summary>
internal static class DashboardContractEvidence
{
    internal const string Goal = "0016c-dashboard-refresh-contract";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string Probes = "docs/evidence/" + Goal + "/probes";
    internal const string Mutations = "docs/evidence/" + Goal + "/mutations";
    internal const string GoalFile = "goals/" + Goal + ".md";
    internal const string EvidenceFile = "docs/evidence/" + Goal + ".md";
    internal const string FixturesRoot = "tests/Ghcp.CodecTests/Fixtures";
    internal const string SchemaRoot = "contract/dashboard";

    /// <summary>The ten snapshots 0016c froze; 0020 adds dashboard-m365 outside this record.</summary>
    internal static readonly string[] Schemas =
    [
        SchemaRoot + "/dashboard-account-authentication.schema.json",
        SchemaRoot + "/dashboard-account-routing.schema.json",
        SchemaRoot + "/dashboard-accounts.schema.json",
        SchemaRoot + "/dashboard-behavior.schema.json",
        SchemaRoot + "/dashboard-envelope.schema.json",
        SchemaRoot + "/dashboard-error.schema.json",
        SchemaRoot + "/dashboard-metadata-refresh.schema.json",
        SchemaRoot + "/dashboard-models.schema.json",
        SchemaRoot + "/dashboard-overview.schema.json",
        SchemaRoot + "/dashboard-requests.schema.json",
    ];

    internal static readonly string[] FixtureRoots =
    [
        FixturesRoot + "/DashboardRefresh",
        FixturesRoot + "/DashboardContract",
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

    internal static string EvidencePath(string name) => Path.Combine(Root(), "docs", "evidence", Goal, name);

    internal static string FixturePath(string relative) =>
        Path.Combine(Root(), FixturesRoot, relative.Replace('/', Path.DirectorySeparatorChar));

    internal static string SchemaPath(string fileName) =>
        Path.Combine(Root(), SchemaRoot, fileName);

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static Dictionary<string, List<string>> FileClaims(string directory)
    {
        var claims = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string manifest in Directory.EnumerateFiles(directory, "manifest.json", SearchOption.AllDirectories))
        {
            foreach ((string path, string kind) in ReadManifestClaims(manifest))
            {
                Add(claims, path, kind);
            }
        }

        return claims;
    }

    internal static IEnumerable<(string Path, string Sha256)> ReadManifestClaims(string manifest)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        foreach (JsonElement file in document.RootElement.GetProperty("files").EnumerateArray())
        {
            string path = file.GetProperty("path").GetString()!;
            string sha256 = file.GetProperty("sha256").GetString()!;
            string absolute = Path.Combine(Root(), path);
            if (!File.Exists(absolute))
            {
                throw new InvalidDataException($"{manifest}: claims the missing file {path}");
            }

            if (Sha256(absolute) != sha256)
            {
                throw new InvalidDataException($"{manifest}: {path} does not match its recorded SHA-256");
            }

            yield return (path, sha256);
        }
    }

    internal static Dictionary<string, List<string>> ManifestClaimsByPath(string manifest)
    {
        var claims = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach ((string path, string _) in ReadManifestClaims(manifest))
        {
            Add(claims, path, manifest);
        }

        return claims;
    }

    private static void Add(Dictionary<string, List<string>> claims, string path, string manifest)
    {
        if (!claims.TryGetValue(path, out List<string>? manifests))
        {
            manifests = [];
            claims[path] = manifests;
        }

        manifests.Add(manifest);
    }
}
