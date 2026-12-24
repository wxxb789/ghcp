using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The 0007c evidence paths, its probe root constant, and the file helpers its tests share.</summary>
internal static class NumberHardeningFiles
{
    internal const string Goal = "0007c-rewriter-number-hardening";

    internal const string ProbeRoot = "docs/evidence/0007c-rewriter-number-hardening/probes";

    internal const string EvidenceRoot = "docs/evidence/0007c-rewriter-number-hardening";

    internal static string[] BoundaryDirectories() =>
    [
        "tests/Ghcp.CodecTests/Fixtures/AnthropicMessagesProtocol/invalid/boundary",
        "tests/Ghcp.CodecTests/Fixtures/OpenAiChatProtocol/invalid/boundary",
        "tests/Ghcp.CodecTests/Fixtures/ValidatorBoundaries/responses",
    ];

    internal static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    internal static string FullPath(string relative) => Path.Combine(RepositoryRoot(), relative.Replace('/', Path.DirectorySeparatorChar));

    internal static string Sha256(string relative)
    {
        byte[] bytes = File.ReadAllBytes(FullPath(relative));
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal static JsonDocument Read(string relative) => JsonDocument.Parse(File.ReadAllText(FullPath(relative)));

    internal static IEnumerable<string> Files(string relativeDirectory) =>
        Directory.EnumerateFiles(FullPath(relativeDirectory), "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(RepositoryRoot(), path).Replace('\\', '/'));
}
