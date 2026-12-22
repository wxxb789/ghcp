using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class OracleProvenanceTests
{
    private const string Codec = "tests/Ghcp.CodecTests/Fixtures/";
    private const string Host = "tests/Ghcp.HostTests/Fixtures/";
    private const string ProbeRoot = "docs/evidence/0012-upstream-queue-recovery/probes";
    private const string ProvenanceFixture = "tests/Ghcp.CodecTests/Fixtures/UpstreamRecovery/provenance.json";
    private const string LegacyProbeRoot = "docs/evidence/0008-responses-passthrough/probes";
    private const string LegacyManifest = "legacy-0008.manifest.json";

    private static readonly (string Directory, string Pattern, SearchOption Depth, int Minimum)[] FixtureRoots =
    [
        (Codec + "CopilotResponsesWire", "*", SearchOption.AllDirectories, 75),
        (Codec + "OpenAiResponsesProtocol", "*", SearchOption.AllDirectories, 80),
        (Host + "ResponsesResources", "*", SearchOption.AllDirectories, 120),
        ("bench/scenarios/s7", "*", SearchOption.AllDirectories, 2),
        (Codec + "UpstreamAdmission", "*", SearchOption.AllDirectories, 690),
        (Codec + "UpstreamRecovery", "*", SearchOption.AllDirectories, 2),
        (Codec + "RequestGuard", "*", SearchOption.AllDirectories, 1),
        (Codec + "GenerativePipeline/OverloadFallback", "*", SearchOption.AllDirectories, 1),
        (Host + "UpstreamRecovery", "*", SearchOption.AllDirectories, 120),
        (Host + "ErrorDialect", "*-queue.*", SearchOption.TopDirectoryOnly, 30),
        (Host + "ResponsesResources", "*-queue.*", SearchOption.TopDirectoryOnly, 30),
    ];

    private static readonly (string Directory, string Pattern, int Minimum)[] LegacyOracleThresholds =
    [
        (Codec + "CopilotResponsesWire", "*.oracle.json", 40),
        (Codec + "CopilotResponsesWire/response", "*.oracle.*", 35),
        (Codec + "OpenAiResponsesProtocol/invalid", "*.error.json", 80),
        (Host + "ResponsesResources", "*.oracle.json", 30),
        ("bench/scenarios/s7", "upstream.responses.oracle.json", 1),
        ("bench/scenarios/s7", "response.client.sse", 1),
    ];

    private static readonly (string Directory, string Reason)[] LegacyUnmanifestedRoots =
    [
        (Codec + "CopilotChatWire", "0005 frozen without per-file manifests"),
        (Codec + "OpenAiChatProtocol", "0005 frozen without per-file manifests"),
        ("bench/scenarios/s2", "0005 frozen without per-file manifests"),
        (Codec + "CopilotMessagesWire", "0006 frozen without per-file manifests"),
        (Codec + "AnthropicMessagesProtocol", "0006 frozen without per-file manifests"),
        (Codec + "ModelResolution", "0006 frozen without per-file manifests"),
        (Host + "ErrorDialect", "0006 frozen without per-file manifests; 0012 queue glob is in scope"),
    ];

    private static readonly string[] PinNames =
    [
        "Math.random", "performance.now", "Date.now", "globalThis.setTimeout", "globalThis.clearTimeout", "crypto.randomUUID",
    ];

    [Test, Timeout(10_000)]
    public async Task EveryScopedFileHasExactlyOneMatchingManifestEntry(CancellationToken ct)
    {
        string root = FindRepoRoot();
        ILookup<string, OracleManifestEntry> manifest = ReadManifestEntries(root).ToLookup(entry => entry.Path, StringComparer.Ordinal);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach ((string directory, string pattern, SearchOption depth, int minimum) in FixtureRoots)
        {
            // The provenance manifest is a probe mirror, not an oracle fixture: it is compared
            // byte-for-byte with the probe copy and has no per-file manifest entry of its own.
            string fullDirectory = Path.Combine(root, directory);
            string[] files = Directory.Exists(fullDirectory)
                ? Directory.GetFiles(fullDirectory, pattern, depth)
                    .Where(file => !string.Equals(Relative(root, file), ProvenanceFixture, StringComparison.Ordinal))
                    .ToArray()
                : [];
            if (files.Length < minimum)
            {
                problems.Add($"{directory}/{pattern}: {files.Length} < {minimum}");
            }
            foreach (string file in files)
            {
                ct.ThrowIfCancellationRequested();
                string relative = Relative(root, file);
                if (!covered.Add(relative))
                {
                    continue;
                }

                OracleManifestEntry[] entries = manifest[relative].ToArray();
                if (entries.Length != 1)
                {
                    problems.Add($"{relative}: expected exactly one manifest entry, found {entries.Length}");
                }
                else if (entries[0].Sha256 != Sha256(file))
                {
                    problems.Add($"{relative}: byte hash differs from {entries[0].Manifest}");
                }
            }
        }

        foreach (IGrouping<string, OracleManifestEntry> entries in manifest)
        {
            ct.ThrowIfCancellationRequested();
            if (!covered.Contains(entries.Key)
                && entries.FirstOrDefault(static row => row.Manifest != LegacyManifest) is { } entry
                && IsInFixtureScope(entry.Path))
            {
                problems.Add($"{entry.Path}: missing file listed in {entry.Manifest}");
            }
        }

        foreach ((string directory, string pattern, int minimum) in LegacyOracleThresholds)
        {
            string fullDirectory = Path.Combine(root, directory);
            int count = Directory.Exists(fullDirectory) ? Directory.GetFiles(fullDirectory, pattern).Length : 0;
            if (count < minimum)
            {
                problems.Add($"{directory}/{pattern}: {count} < {minimum}");
            }
        }

        foreach ((string directory, string reason) in LegacyUnmanifestedRoots)
        {
            if (covered.Any(path => path.StartsWith(directory + "/", StringComparison.Ordinal)
                && !(directory == Host + "ErrorDialect" && Path.GetFileName(path).Contains("-queue.", StringComparison.Ordinal))))
            {
                problems.Add($"Unmanifested root is in the scoped inventory: {directory} ({reason})");
            }
        }

        await Assert.That(problems).IsEmpty().Because(string.Join('\n', problems));
    }

    [Test, Timeout(10_000)]
    public async Task FrozenManifestMatchesFilesOrSupersededEntries(CancellationToken ct)
    {
        string root = FindRepoRoot();
        OracleManifestEntry[] entries = ReadManifestEntries(root).Where(entry => entry.Manifest == LegacyManifest).ToArray();
        Dictionary<string, Superseded> retired = ReadSuperseded(root).ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var problems = new List<string>();
        await Assert.That(entries.Length).IsGreaterThanOrEqualTo(400);
        foreach (OracleManifestEntry entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!FixtureRoots.Take(4).Any(fixture => entry.Path.StartsWith(fixture.Directory + "/", StringComparison.Ordinal)))
            {
                continue;
            }

            string target = Path.Combine(root, entry.Path);
            if (File.Exists(target) ? Sha256(target) != entry.Sha256
                : !retired.TryGetValue(entry.Path, out Superseded? replaced) || replaced.Manifest != LegacyManifest || replaced.Sha256 != entry.Sha256)
            {
                problems.Add(entry.Path);
            }
        }

        await Assert.That(problems).IsEmpty().Because(string.Join('\n', problems));
    }

    [Test, Timeout(10_000)]
    public async Task SupersededFilesAreAbsentAndMatchTheirPriorManifest(CancellationToken ct)
    {
        string root = FindRepoRoot();
        ILookup<string, OracleManifestEntry> prior = ReadManifestEntries(root).ToLookup(entry => entry.Path, StringComparer.Ordinal);
        Superseded[] retired = ReadSuperseded(root);
        await Assert.That(retired.Length).IsEqualTo(16);
        await Assert.That(retired.Select(entry => entry.Path).Distinct(StringComparer.Ordinal).Count()).IsEqualTo(16);
        foreach (Superseded entry in retired)
        {
            ct.ThrowIfCancellationRequested();
            await Assert.That(entry.Goal).IsEqualTo("0012").Because(entry.Path);
            await Assert.That(entry.Sha256.Length).IsEqualTo(64).Because(entry.Path);
            await Assert.That(File.Exists(Path.Combine(root, entry.Path))).IsFalse().Because(entry.Path);
            if (entry.Manifest is not null)
            {
                OracleManifestEntry[] matches = prior[entry.Path].Where(item => item.Manifest == entry.Manifest).ToArray();
                await Assert.That(matches.Length).IsEqualTo(1).Because(entry.Path);
                await Assert.That(matches[0].Sha256).IsEqualTo(entry.Sha256).Because(entry.Path);
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task AstInventoryBindsOracleCallsAndClockPinsToGeneratorBytes(CancellationToken ct)
    {
        string root = FindRepoRoot();
        string[] legacy = Directory.GetFiles(Path.Combine(root, LegacyProbeRoot), "generate-*.ts");
        string[] current = Directory.GetFiles(Path.Combine(root, ProbeRoot), "generate-*.ts");
        await Assert.That(legacy.Length).IsGreaterThanOrEqualTo(5);
        await Assert.That(current.Length).IsGreaterThanOrEqualTo(5);
        byte[] fixtureBytes = File.ReadAllBytes(Path.Combine(root, ProvenanceFixture));
        byte[] probeBytes = File.ReadAllBytes(Path.Combine(root, ProbeRoot, "provenance.json"));
        using JsonDocument document = JsonDocument.Parse(fixtureBytes);
        Dictionary<string, JsonElement> inventory = document.RootElement.EnumerateArray()
            .ToDictionary(node => node.GetProperty("path").GetString()!, StringComparer.Ordinal);
        await Assert.That(inventory.Count).IsEqualTo(legacy.Length + current.Length);
        foreach (string script in legacy.Concat(current))
        {
            ct.ThrowIfCancellationRequested();
            string path = Relative(root, script);
            JsonElement entry = inventory[path];
            await Assert.That(Sha256(script)).IsEqualTo(entry.GetProperty("sha256").GetString()).Because(path);
            JsonElement[] imports = entry.GetProperty("imports").EnumerateArray()
                .Where(node => node.GetProperty("specifier").GetString()!.Contains("ghc-proxy/src/", StringComparison.Ordinal)).ToArray();
            await Assert.That(imports.Length).IsGreaterThan(0).Because(path);
            string[] called = entry.GetProperty("calledBindings").EnumerateArray().Select(node => node.GetString()!).ToArray();
            string[] identifiers = entry.GetProperty("callIdentifiers").EnumerateArray().Select(node => node.GetString()!).ToArray();
            await Assert.That(imports.SelectMany(node => node.GetProperty("bindings").EnumerateArray().Select(binding => binding.GetString()!))
                .Intersect(called, StringComparer.Ordinal).Intersect(identifiers, StringComparer.Ordinal)).IsNotEmpty().Because(path);
            if (path.StartsWith(ProbeRoot + "/", StringComparison.Ordinal))
            {
                int firstImport = entry.GetProperty("firstSourceImport").GetInt32();
                await Assert.That(firstImport).IsEqualTo(imports.Min(node => node.GetProperty("position").GetInt32())).Because(path);
                await Assert.That(imports.All(node => node.GetProperty("kind").ValueEquals("ImportCall"))).IsTrue().Because(path);
                foreach (string pin in PinNames)
                {
                    JsonElement positions = entry.GetProperty("pins").GetProperty(pin);
                    await Assert.That(positions.GetArrayLength()).IsGreaterThan(0).Because(path + ": " + pin);
                    await Assert.That(positions.EnumerateArray().All(node => node.GetInt32() < firstImport)).IsTrue().Because(path + ": " + pin);
                }

                string output = Path.Combine(Path.GetDirectoryName(script)!, Path.GetFileNameWithoutExtension(script));
                await Assert.That(File.Exists(output + ".out.txt")).IsTrue().Because(path);
                await Assert.That(File.Exists(output + ".manifest.json")).IsTrue().Because(path);
            }
        }

        await Assert.That(fixtureBytes.AsSpan().SequenceEqual(probeBytes)).IsTrue().Because(ProvenanceFixture);
    }

    [Test, Timeout(10_000)]
    public async Task GeneratedQueueAndRouteMetadataRecordsVirtualDeterminism(CancellationToken ct)
    {
        string root = FindRepoRoot();
        (string Directory, string Pattern, int Minimum)[] groups =
        [
            (Codec + "UpstreamAdmission", "*.meta.json", 230),
            (Codec + "UpstreamRecovery", "meta.json", 1),
            (Codec + "GenerativePipeline/OverloadFallback", "meta.json", 1),
            (Host + "UpstreamRecovery/Route", "*.meta.json", 30),
            (Host + "ErrorDialect", "*-queue.meta.json", 6),
            (Host + "ResponsesResources", "*-queue.meta.json", 6),
        ];
        foreach ((string directory, string pattern, int minimum) in groups)
        {
            string[] files = Directory.GetFiles(Path.Combine(root, directory), pattern);
            await Assert.That(files.Length).IsGreaterThanOrEqualTo(minimum).Because(directory);
            foreach (string file in files)
            {
                ct.ThrowIfCancellationRequested();
                using JsonDocument document = Load(file);
                JsonElement meta = document.RootElement;
                await Assert.That(meta.GetProperty("random").ValueKind).IsEqualTo(JsonValueKind.Number).Because(file);
                await Assert.That(meta.GetProperty("maxRetries").ValueKind).IsEqualTo(JsonValueKind.Number).Because(file);
                await Assert.That(meta.GetProperty("virtualClock").GetBoolean()).IsTrue().Because(file);
                if (directory == Codec + "UpstreamRecovery")
                {
                    _ = DateTimeOffset.FromUnixTimeMilliseconds(meta.GetProperty("start").GetInt64());
                }
                else
                {
                    await Assert.That(meta.GetProperty("startTime").TryGetDateTimeOffset(out _)).IsTrue().Because(file);
                }
            }
        }
    }

    private static IEnumerable<OracleManifestEntry> ReadManifestEntries(string root)
    {
        foreach (string manifest in Directory.GetFiles(Path.Combine(root, ProbeRoot), "*.manifest.json"))
        {
            using JsonDocument document = Load(manifest);
            foreach (JsonElement entry in document.RootElement.EnumerateArray())
            {
                yield return new OracleManifestEntry(entry.GetProperty("path").GetString()!, entry.GetProperty("sha256").GetString()!, Path.GetFileName(manifest));
            }
        }
    }

    private static Superseded[] ReadSuperseded(string root)
    {
        using JsonDocument document = Load(Path.Combine(root, ProbeRoot, "superseded.json"));
        return document.RootElement.EnumerateArray().Select(node => new Superseded(
            node.GetProperty("path").GetString()!, node.GetProperty("sha256").GetString()!, node.GetProperty("supersededBy").GetString()!,
            node.GetProperty("manifest").GetString())).ToArray();
    }

    private static JsonDocument Load(string path) => JsonDocument.Parse(File.ReadAllBytes(path));
    private static string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static bool IsInFixtureScope(string path) => FixtureRoots.Any(fixture =>
        path.StartsWith(fixture.Directory + "/", StringComparison.Ordinal)
        && (fixture.Depth == SearchOption.AllDirectories || Path.GetDirectoryName(path.AsSpan()).SequenceEqual(fixture.Directory))
        && FileSystemName.MatchesSimpleExpression(fixture.Pattern, Path.GetFileName(path.AsSpan()), ignoreCase: false));

    internal static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found above " + AppContext.BaseDirectory);
    }

    private sealed record OracleManifestEntry(string Path, string Sha256, string Manifest);
    private sealed record Superseded(string Path, string Sha256, string Goal, string? Manifest);
}
