using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0014b evidence tree, fixture roots, pinned commit and manifest helpers.</summary>
internal static class DecisionsEvidence
{
    internal const string Goal = "0014b-decisions-systemone";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string Probes = "docs/evidence/" + Goal + "/probes";
    internal const string Mutations = "docs/evidence/" + Goal + "/mutations";
    internal const string GoalFile = "goals/" + Goal + ".md";
    internal const string EvidenceFile = "docs/evidence/" + Goal + ".md";
    internal const string DecisionsFixtures = "tests/Ghcp.CodecTests/Fixtures/Decisions";
    internal const string SystemOneFixtures = "tests/Ghcp.CodecTests/Fixtures/SystemOne";
    internal const string SmokeExpected = "docs/evidence/" + Goal + "/smoke-expected.json";

    internal static readonly string[] FixtureRoots =
    [
        DecisionsFixtures,
        SystemOneFixtures,
    ];

    internal static readonly string[] GeneratorScripts =
    [
        "generate-decisions-validation.ts",
        "generate-decisions-translation.ts",
        "generate-decisions-errors.ts",
        "generate-systemone.ts",
        "generate-decisions-route.ts",
        "generate-systemone-route.ts",
        "parse-count-thresholds.ts",
        "parse-mutation-plan.ts",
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

    internal static string FilePath(string relative) => Path.Combine(Root(), relative.Replace('/', Path.DirectorySeparatorChar));

    internal static async Task<JsonDocument> ReadJsonAsync(string relative, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(FilePath(relative), ct));

    internal static async Task<JsonDocument> EvidenceJsonAsync(string name, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(EvidencePath(name), ct));

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static Dictionary<string, List<string>> Claims(string root)
    {
        var claims = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string manifest in Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            JsonElement files = document.RootElement.GetProperty("files");
            foreach (JsonElement file in files.EnumerateArray())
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

                if (!claims.TryGetValue(path, out List<string>? manifests))
                {
                    manifests = [];
                    claims[path] = manifests;
                }

                manifests.Add(manifest);
            }
        }

        return claims;
    }
}
