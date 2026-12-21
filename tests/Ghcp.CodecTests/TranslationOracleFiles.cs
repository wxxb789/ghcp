using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

internal static class TranslationOracleFiles
{
    internal const string Goal = "0007a-canonical-ir-chat-translation";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";
    internal const string Probes = "docs/evidence/" + Goal + "/probes";
    internal const string Codec = "tests/Ghcp.CodecTests/Fixtures";
    internal const string Host = "tests/Ghcp.HostTests/Fixtures";

    internal static string RepoRoot()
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

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static Dictionary<string, string> ManifestFiles(string root)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string manifest in Directory.EnumerateFiles(Path.Combine(root, Probes), "*.manifest.json"))
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            JsonElement manifestRoot = document.RootElement;
            if (manifestRoot.GetProperty("ghcProxyCommit").GetString() != PinnedCommit
                || !manifestRoot.GetProperty("ghcProxyClean").GetBoolean()
                || manifestRoot.GetProperty("bunVersion").GetString() != "1.4.5")
            {
                throw new InvalidDataException($"Wrong reference provenance in {manifest}");
            }

            foreach (JsonElement entry in manifestRoot.GetProperty("files").EnumerateArray())
            {
                string path = entry.GetProperty("path").GetString()!;
                string absolute = Path.GetFullPath(path, root);
                if (!string.Equals(Path.GetRelativePath(root, absolute).Replace('\\', '/'), path, StringComparison.Ordinal)
                    || path.StartsWith("../", StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"Path is not a canonical repository-relative path: {path}");
                }

                files.Add(path, entry.GetProperty("sha256").GetString()!);
            }
        }

        return files;
    }

    internal static IEnumerable<string> Paths(string root, string relative, string pattern = "*") =>
        Directory.EnumerateFiles(Path.Combine(root, relative), pattern, SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));
}
