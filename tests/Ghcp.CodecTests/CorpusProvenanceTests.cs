using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// Provenance of the recorded corpus: the capture run's artifacts, the install metadata, and the
/// capture record's digests against the files that are actually committed.
/// </summary>
public sealed class CorpusProvenanceTests
{
    private const string Goal = "0007b-real-request-corpus";

    private static string EvidenceDirectory => Path.Combine(RepoRoot(), "docs", "evidence", Goal);

    private static string CorpusDirectory => Path.Combine(RepoRoot(), "tests", "Ghcp.CodecTests", "Fixtures", "Corpus");

    private static bool IsExpectedArtifactName(string name) =>
        name is "corpus-capture-cli" or "corpus-capture-log" or "corpus-capture-redacted";

    private static bool IsRedactedLayoutEntry(string entry) =>
        entry == "capture-record.json"
        || entry == "ignored.json"
        || entry.StartsWith("messages/claude-code/", StringComparison.Ordinal)
        || entry.StartsWith("count_tokens/claude-code/", StringComparison.Ordinal);

    private static bool VersionsAgree(string? left, string? right) =>
        string.Equals(left, right, StringComparison.Ordinal);

    [Test, Timeout(10_000)]
    public async Task ArtifactsAreExactlyTheThreeExpected(CancellationToken ct)
    {
        using JsonDocument listing = Read(Path.Combine(EvidenceDirectory, "artifact-listing.json"));
        JsonElement artifacts = listing.RootElement.GetProperty("artifacts");

        string[] names = artifacts.EnumerateArray().Select(static entry => entry.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToArray();
        await Assert.That(string.Join(",", names)).IsEqualTo("corpus-capture-cli,corpus-capture-log,corpus-capture-redacted");
        await Assert.That(IsExpectedArtifactName("corpus-capture-extra")).IsFalse().Because("an extra artifact name must be rejected");
        await Assert.That(IsRedactedLayoutEntry("outside/payload.json")).IsFalse().Because("an outside-layout entry must be rejected");

        foreach (JsonElement artifact in artifacts.EnumerateArray())
        {
            string name = artifact.GetProperty("name").GetString()!;
            await Assert.That(IsExpectedArtifactName(name)).IsTrue().Because(name);
            string[] entries = artifact.GetProperty("entries").EnumerateArray().Select(static entry => entry.GetString()!).ToArray();

            switch (name)
            {
                case "corpus-capture-cli":
                    await Assert.That(string.Join(",", entries.Order(StringComparer.Ordinal))).IsEqualTo("cli-install.json,cli.tar");
                    break;
                case "corpus-capture-log":
                    await Assert.That(entries.Length).IsEqualTo(1);
                    await Assert.That(entries[0].EndsWith(".log", StringComparison.Ordinal)).IsTrue();
                    break;
                default:
                    await Assert.That(entries.Contains("capture-record.json")).IsTrue();
                    foreach (string entry in entries.Where(static entry => entry != "capture-record.json"))
                    {
                        await Assert.That(IsRedactedLayoutEntry(entry)).IsTrue().Because(entry);
                    }

                    break;
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task InstallMetadataMatchesThePinnedCorpus(CancellationToken ct)
    {
        using JsonDocument install = Read(Path.Combine(EvidenceDirectory, "cli-install.json"));
        JsonElement root = install.RootElement;
        await Assert.That(root.GetProperty("installExit").GetInt32()).IsEqualTo(0);
        await Assert.That(root.GetProperty("versionExit").GetInt32()).IsEqualTo(0);

        using JsonDocument pin = Read(Path.Combine(CorpusDirectory, "capture", "cli-pin.json"));
        using JsonDocument manifest = Read(Path.Combine(CorpusDirectory, "corpus-manifest.json"));
        JsonElement cliPackage = manifest.RootElement.GetProperty("cliPackage");

        string installVersion = root.GetProperty("version").GetString()!;
        string pinVersion = pin.RootElement.GetProperty("version").GetString()!;
        await Assert.That(VersionsAgree(installVersion, pinVersion)).IsTrue()
            .Because("the installed package.json version must equal cli-pin.json");
        await Assert.That(VersionsAgree(cliPackage.GetProperty("version").GetString(), pinVersion)).IsTrue()
            .Because("the manifest cliPackage.version must equal cli-pin.json");
        await Assert.That(VersionsAgree("2.1.100", "2.1.101")).IsFalse()
            .Because("a mismatched package.json version must be rejected");
        await Assert.That(cliPackage.GetProperty("name").GetString()).IsEqualTo(root.GetProperty("name").GetString());
        await Assert.That(cliPackage.GetProperty("integrity").GetString()).IsEqualTo(root.GetProperty("integrity").GetString());

        using JsonDocument candidates = Read(Path.Combine(EvidenceDirectory, "candidates.json"));
        string pinned = pin.RootElement.GetProperty("version").GetString()!;
        JsonElement pinnedCandidate = candidates.RootElement.GetProperty("candidates").EnumerateArray()
            .Single(candidate => candidate.GetProperty("version").GetString() == pinned);
        await Assert.That(pinnedCandidate.GetProperty("installExit").GetInt32()).IsEqualTo(0);
        await Assert.That(pinnedCandidate.GetProperty("versionExit").GetInt32()).IsEqualTo(0);
        await Assert.That(candidates.RootElement.GetProperty("pinned").GetString()).IsEqualTo(pinned);
    }

    [Test, Timeout(10_000)]
    public async Task CaptureRecordMatchesTheCommittedCorpus(CancellationToken ct)
    {
        using JsonDocument record = Read(Path.Combine(EvidenceDirectory, "capture-record.json"));
        JsonElement root = record.RootElement;
        await Assert.That(root.GetProperty("scratchDeleted").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("rawFilesWritten").GetInt32()).IsEqualTo(0);

        using JsonDocument manifest = Read(Path.Combine(CorpusDirectory, "corpus-manifest.json"));
        JsonElement listed = manifest.RootElement.GetProperty("files");

        int corpora = 0;
        int messages = 0;
        int countTokens = 0;
        foreach (JsonElement entry in root.GetProperty("outFiles").EnumerateArray())
        {
            string path = entry.GetProperty("path").GetString()!;
            string digest = entry.GetProperty("sha256").GetString()!;

            if (!path.StartsWith("messages/claude-code/", StringComparison.Ordinal)
                && !path.StartsWith("count_tokens/claude-code/", StringComparison.Ordinal))
            {
                // Any other out file is the run's counter file, and it is checked against the manifest below.
                continue;
            }

            corpora++;

            if (path.StartsWith("messages/claude-code/", StringComparison.Ordinal))
            {
                messages++;
            }
            else
            {
                countTokens++;
            }

            string committed = Path.Combine(CorpusDirectory, path.Replace('/', Path.DirectorySeparatorChar));
            await Assert.That(File.Exists(committed)).IsTrue().Because(path);
            await Assert.That(TranslationOracleFiles.Sha256(committed)).IsEqualTo(digest).Because(path);

            string[] manifestDigests = listed.EnumerateArray()
                .Where(candidate => candidate.GetProperty("path").GetString() == path)
                .Select(candidate => candidate.GetProperty("sha256").GetString()!)
                .ToArray();
            await Assert.That(manifestDigests.Length).IsEqualTo(1).Because(path);
            await Assert.That(manifestDigests[0]).IsEqualTo(digest).Because(path);
        }

        JsonElement counts = manifest.RootElement.GetProperty("counts");
        await Assert.That(counts.GetProperty("messages/claude-code").GetInt32()).IsEqualTo(messages);
        await Assert.That(counts.GetProperty("count_tokens/claude-code").GetInt32()).IsEqualTo(countTokens);
        await Assert.That(corpora).IsEqualTo(messages + countTokens);
        await Assert.That(manifest.RootElement.GetProperty("workflowRunId").GetInt64())
            .IsEqualTo(listing(CorpusDirectory).GetProperty("runId").GetInt64());

        await AssertIgnoredJsonMatchesTheCaptureRecord();
    }

    /// <summary>
    /// `ignored.json` is the run's own counter file: the capture record names it by sha256, the corpus commits it,
    /// and the manifest's `ignoredRequests` must be exactly its `ignored` array. Without this, the root-probe counts
    /// are a shape check on a hand-copied number.
    /// </summary>
    private static async Task AssertIgnoredJsonMatchesTheCaptureRecord()
    {
        using JsonDocument record = Read(Path.Combine(EvidenceDirectory, "capture-record.json"));
        JsonElement recorded = record.RootElement.GetProperty("outFiles").EnumerateArray()
            .Single(entry => entry.GetProperty("path").GetString() == "ignored.json");
        string committed = Path.Combine(CorpusDirectory, "ignored.json");

        await Assert.That(File.Exists(committed)).IsTrue();
        await Assert.That(TranslationOracleFiles.Sha256(committed)).IsEqualTo(recorded.GetProperty("sha256").GetString());

        using JsonDocument ignored = Read(committed);
        string[] actual = ignored.RootElement.GetProperty("ignored").EnumerateArray()
            .Select(static entry =>
                $"{entry.GetProperty("method").GetString()} {entry.GetProperty("path").GetString()} {entry.GetProperty("count").GetInt32()}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        using JsonDocument manifest = Read(Path.Combine(CorpusDirectory, "corpus-manifest.json"));
        string[] listed = manifest.RootElement.GetProperty("ignoredRequests").EnumerateArray()
            .Select(static entry =>
                $"{entry.GetProperty("method").GetString()} {entry.GetProperty("path").GetString()} {entry.GetProperty("count").GetInt32()}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        await Assert.That(string.Join(";", listed)).IsEqualTo(string.Join(";", actual));
    }

    private static JsonElement listing(string corpusDirectory)
    {
        using JsonDocument document = Read(Path.Combine(RepoRoot(), "docs", "evidence", Goal, "artifact-listing.json"));
        _ = corpusDirectory;
        return document.RootElement.Clone();
    }

    private static JsonDocument Read(string path) => JsonDocument.Parse(File.ReadAllBytes(path));

    private static string RepoRoot() => TranslationOracleFiles.RepoRoot();

    [Test, Timeout(10_000)]
    public async Task OracleManifestCoversTheGeneratedSidecars(CancellationToken ct)
    {
        _ = ct;
        string manifestPath = Path.Combine(EvidenceDirectory, "probes", "generate-corpus-oracles.manifest.json");
        using JsonDocument manifest = Read(manifestPath);
        JsonElement root = manifest.RootElement;
        await Assert.That(root.GetProperty("ghcProxyCommit").GetString())
            .IsEqualTo("ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f");
        await Assert.That(root.GetProperty("ghcProxyClean").GetBoolean()).IsTrue();

        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entry in root.GetProperty("files").EnumerateArray())
        {
            string path = entry.GetProperty("path").GetString()!;
            string digest = entry.GetProperty("sha256").GetString()!;
            await Assert.That(claimed.Add(path)).IsTrue().Because(path);
            string full = Path.Combine(RepoRoot(), path.Replace('/', Path.DirectorySeparatorChar));
            await Assert.That(File.Exists(full)).IsTrue().Because(path);
            await Assert.That(TranslationOracleFiles.Sha256(full)).IsEqualTo(digest).Because(path);
        }

        string messages = Path.Combine(CorpusDirectory, "messages", "claude-code");
        string prefix = "tests/Ghcp.CodecTests/Fixtures/Corpus/";
        string[] sidecars = Directory.GetFiles(messages, "*.json")
            .Where(static file => Path.GetFileName(file).Contains(".meta.", StringComparison.Ordinal)
                || Path.GetFileName(file).Contains(".oracle.", StringComparison.Ordinal)
                || Path.GetFileName(file).Contains(".out.", StringComparison.Ordinal))
            .Select(file => prefix + Path.GetRelativePath(CorpusDirectory, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(sidecars.Length).IsEqualTo(138);
        await Assert.That(claimed.SetEquals(sidecars)).IsTrue().Because("the oracle manifest must claim every generated sidecar exactly once");
    }
}
