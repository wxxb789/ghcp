using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0009 evidence root and the manifest lookups its provenance suites share.</summary>
internal static class MessagesToResponsesEvidence
{
    internal const string Root = "docs/evidence/0009-messages-responses-translation";
    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";

    internal static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(System.IO.Path.Combine(directory, "Ghcp.slnx")))
        {
            directory = System.IO.Path.GetDirectoryName(directory);
        }

        return directory ?? throw new InvalidOperationException("Repository root not found.");
    }

    internal static string Path(string relative) => System.IO.Path.Combine(RepositoryRoot(), relative);

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static IEnumerable<string> Manifests()
    {
        foreach (string path in Directory
            .EnumerateFiles(Path(Root + "/probes"), "*.manifest.json")
            .Order(StringComparer.Ordinal))
        {
            yield return path;
        }
    }

    internal static JsonDocument ReadManifest(string path) => JsonDocument.Parse(File.ReadAllBytes(path));
}
