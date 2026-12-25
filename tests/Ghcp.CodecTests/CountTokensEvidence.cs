using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The goal's own evidence tree: paths, the pinned reference commit and the manifest readers.</summary>
internal static class CountTokensEvidence
{
    internal const string Goal = "0007d-count-tokens-tokenizer";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string Probes = "docs/evidence/" + Goal + "/probes";
    internal const string Fixtures = "tests/Ghcp.CodecTests/Fixtures/MessagesCountTokens";
    internal const string Mutations = "docs/evidence/" + Goal + "/mutations";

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
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
    }

    /// <summary>Every `manifest.json` under the fixture root, each claiming `{path, sha256}` files.</summary>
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
