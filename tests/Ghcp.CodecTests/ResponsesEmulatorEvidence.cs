using System.Security.Cryptography;

namespace Ghcp.CodecTests;

internal static class ResponsesEmulatorEvidence
{
    internal const string GoalStem = "0015-responses-emulator";

    internal const string EvidenceRoot = "docs/evidence/" + GoalStem;

    internal const string ProbesRoot = EvidenceRoot + "/probes";

    internal const string MutationsRoot = EvidenceRoot + "/mutations";

    internal const string GoalFile = "goals/" + GoalStem + ".md";

    internal const string EvidenceFile = "docs/evidence/" + GoalStem + ".md";

    internal const string PinnedCommit = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f";

    internal const string CodecFixtures = "tests/Ghcp.CodecTests/Fixtures/ResponsesEmulator";

    internal const string HostFixtures = "tests/Ghcp.HostTests/Fixtures/ResponsesEmulator";

    internal static string RepositoryRoot() => CrossWireFallbackEvidence.RepositoryRoot();

    internal static string FilePath(string relative) =>
        Path.Combine(RepositoryRoot(), relative.Replace('/', Path.DirectorySeparatorChar));

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static string Sha256Lf(string path)
    {
        string normalized = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)));
    }
}
