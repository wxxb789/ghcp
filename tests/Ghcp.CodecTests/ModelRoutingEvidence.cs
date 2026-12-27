using System.Security.Cryptography;

namespace Ghcp.CodecTests;

internal static class ModelRoutingEvidence
{
    internal const string GoalStem = "0011a-model-routing-policy";

    internal const string EvidenceRoot = "docs/evidence/0011a-model-routing-policy";

    internal const string ProbesRoot = EvidenceRoot + "/probes";

    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";

    internal static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Ghcp.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory ?? throw new InvalidOperationException("Repository root not found.");
    }

    internal static string FilePath(string relative) => Path.Combine(RepositoryRoot(), relative);

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
