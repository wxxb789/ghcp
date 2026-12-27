using System.Security.Cryptography;

namespace Ghcp.CodecTests;

internal static class CrossWireFallbackEvidence
{
    internal const string GoalStem = "0011c-cross-wire-overload-fallback";

    internal const string EvidenceRoot = "docs/evidence/0011c-cross-wire-overload-fallback";

    internal const string ProbesRoot = EvidenceRoot + "/probes";

    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";

    internal const string FrozenOracleRelative =
        "tests/Ghcp.CodecTests/Fixtures/GenerativePipeline/OverloadFallback/eligibility.oracle.json";

    internal const string FrozenOracleSha = "a00adb4d72ed47d8c43d9d9ee899a34ae27c004ea555d04beb1b1cc709cab8a2";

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
