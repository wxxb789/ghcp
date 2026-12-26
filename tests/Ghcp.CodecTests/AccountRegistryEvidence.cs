using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0013b goal's own evidence tree: paths, pinned reference and fixture claims.</summary>
internal static class AccountRegistryEvidence
{
    internal const string Goal = "0013b-account-registry-ghe";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string Probes = "docs/evidence/" + Goal + "/probes";
    internal const string Fixtures = "tests/Ghcp.CodecTests/Fixtures/GitHubEnterpriseDomain";
    internal const string Mutations = "docs/evidence/" + Goal + "/mutations";
    internal const string GoalFile = "goals/" + Goal + ".md";
    internal const string EvidenceFile = "docs/evidence/" + Goal + ".md";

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

    internal static string FixturePath(params string[] parts) =>
        Path.Combine([Root(), Fixtures, .. parts]);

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
