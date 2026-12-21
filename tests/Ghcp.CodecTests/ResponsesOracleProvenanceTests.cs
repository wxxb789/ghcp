using System.Security.Cryptography;
using System.Text;

namespace Ghcp.CodecTests;

public sealed class ResponsesOracleProvenanceTests
{
    private static readonly string[] FixtureRoots =
    [
        "tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire",
        "tests/Ghcp.CodecTests/Fixtures/OpenAiResponsesProtocol",
        "tests/Ghcp.HostTests/Fixtures/ResponsesResources",
        "bench/scenarios/s7",
    ];

    [Test, Timeout(10_000)]
    public async Task EveryFixtureFileIsNamedInExactlyOneManifestWithMatchingSha256(CancellationToken ct)
    {
        string root = FindRepoRoot();
        Dictionary<string, List<ManifestEntry>> manifests = ReadManifests(root);
        var files = new List<(string RelativePath, string Sha256)>();
        foreach (string fixtureRoot in FixtureRoots)
        {
            string fullRoot = Path.Combine(root, fixtureRoot);
            foreach (string file in Directory.GetFiles(fullRoot, "*", SearchOption.AllDirectories))
            {
                files.Add((Path.GetRelativePath(root, file).Replace('\\', '/'), FileSha256(file)));
            }
        }

        List<string> failures = FindManifestProblems(files, manifests);
        await Assert.That(failures.Count).IsEqualTo(0).Because(string.Join("\n", failures));
        await Assert.That(files.Count).IsGreaterThanOrEqualTo(400);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ManifestProblemsCoverMissingDuplicateAndMismatchedEntries(CancellationToken ct)
    {
        const string manifest = "generate-test.out.txt";
        var manifests = new Dictionary<string, List<ManifestEntry>>(StringComparer.Ordinal)
        {
            ["tests/fixtures/a.json"] = [new ManifestEntry(manifest, new string('a', 64))],
            ["tests/fixtures/b.json"] =
            [
                new ManifestEntry(manifest, new string('b', 64)),
                new ManifestEntry(manifest, new string('b', 64)),
            ],
            ["tests/fixtures/c.json"] = [new ManifestEntry(manifest, new string('c', 64))],
        };
        (string RelativePath, string Sha256)[] files =
        [
            ("tests/fixtures/a.json", new string('a', 64)),
            ("tests/fixtures/b.json", new string('b', 64)),
            ("tests/fixtures/c.json", new string('d', 64)),
            ("tests/fixtures/missing.json", new string('e', 64)),
        ];

        List<string> failures = FindManifestProblems(files, manifests);
        await Assert.That(failures.Any(static failure => failure.Contains("missing manifest entry", StringComparison.Ordinal))).IsTrue();
        await Assert.That(failures.Any(static failure => failure.Contains("duplicate manifest entries", StringComparison.Ordinal))).IsTrue();
        await Assert.That(failures.Any(static failure => failure.Contains("tests/fixtures/c.json", StringComparison.Ordinal))).IsTrue();
        await Assert.That(failures.Count).IsEqualTo(3);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OracleAndExpectedInventoryIsCoveredByManifests(CancellationToken ct)
    {
        string root = FindRepoRoot();
        Dictionary<string, List<ManifestEntry>> manifests = ReadManifests(root);
        var failures = new List<string>();
        var expectedGroups = new (string Directory, string Pattern, int Minimum)[]
        {
            ("tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire", "*.oracle.json", 40),
            ("tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire/response", "*.oracle.*", 35),
            ("tests/Ghcp.CodecTests/Fixtures/OpenAiResponsesProtocol/invalid", "*.error.json", 80),
            ("tests/Ghcp.HostTests/Fixtures/ResponsesResources", "*.oracle.json", 30),
            ("bench/scenarios/s7", "upstream.responses.oracle.json", 1),
            ("bench/scenarios/s7", "response.client.sse", 1),
        };
        foreach ((string directory, string pattern, int minimum) in expectedGroups)
        {
            string[] files = Directory.GetFiles(Path.Combine(root, directory), pattern);
            if (files.Length < minimum)
            {
                failures.Add($"{directory}/{pattern}: {files.Length} < {minimum}");
            }

            foreach (string file in files)
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!manifests.TryGetValue(relative, out List<ManifestEntry>? entries) || entries.Count != 1)
                {
                    failures.Add(relative);
                    continue;
                }

                if (!string.Equals(entries[0].Sha256, FileSha256(file), StringComparison.Ordinal))
                {
                    failures.Add(relative);
                }
            }
        }

        await Assert.That(failures.Count).IsEqualTo(0).Because(string.Join("\n", failures));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EveryGeneratorImportsAndCallsGhcProxySource(CancellationToken ct)
    {
        string root = FindRepoRoot();
        string probes = Path.Combine(root, "docs", "evidence", "0008-responses-passthrough", "probes");
        string[] generators = Directory.GetFiles(probes, "generate-*.ts").Order(StringComparer.Ordinal).ToArray();
        await Assert.That(generators.Length).IsGreaterThanOrEqualTo(5);
        foreach (string generator in generators)
        {
            string source = await File.ReadAllTextAsync(generator, ct);
            TypeScriptModuleAnalyzer.Analysis analysis = TypeScriptModuleAnalyzer.Analyze(source);

            string scriptName = Path.GetFileName(generator);
            await Assert.That(analysis.ImportsGhcProxySource).IsTrue().Because(scriptName + " must import ghc-proxy/src");
            await Assert.That(analysis.CallsOracleEntrypoint).IsTrue()
                .Because(scriptName + " must call an approved ghc-proxy/src oracle entrypoint by module and export name");
            await Assert.That(analysis.ImportedBindings.Count).IsGreaterThan(0).Because(scriptName);

            string manifest = Path.Combine(probes, Path.GetFileNameWithoutExtension(generator) + ".out.txt");
            await Assert.That(File.Exists(manifest)).IsTrue().Because(manifest);
            string manifestText = await File.ReadAllTextAsync(manifest, ct);
            await Assert.That(manifestText.Contains("wrote ", StringComparison.Ordinal)).IsTrue().Because(manifest);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GeneratorAnalysisRequiresAnActualImportedBindingCall(CancellationToken ct)
    {
        const string importLine = "import { createServer } from 'file:///Q:/repos/ghc-proxy/src/server.ts'\n";
        TypeScriptModuleAnalyzer.Analysis positive = TypeScriptModuleAnalyzer.Analyze(
            importLine + "const app = createServer({ logRequests: false })\n");
        await Assert.That(positive.ImportsGhcProxySource).IsTrue();
        await Assert.That(positive.CallsOracleEntrypoint).IsTrue();
        await Assert.That(positive.ImportedBindings.Contains("createServer")).IsTrue();

        TypeScriptModuleAnalyzer.Analysis unused = TypeScriptModuleAnalyzer.Analyze(
            importLine + "const table = { a: 1 }\n");
        await Assert.That(unused.ImportsGhcProxySource).IsTrue();
        await Assert.That(unused.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis commented = TypeScriptModuleAnalyzer.Analyze(
            importLine
            + "// createServer({})\n/* createServer({}) */\nconst s = 'createServer('\nconst t = `createServer(`\n");
        await Assert.That(commented.ImportsGhcProxySource).IsTrue();
        await Assert.That(commented.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis declaredOnly = TypeScriptModuleAnalyzer.Analyze(
            importLine
            + "function createServer(options) { return options }\nconst table = { createServer() { return 1 } }\n");
        await Assert.That(declaredOnly.ImportsGhcProxySource).IsTrue();
        await Assert.That(declaredOnly.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis aliased = TypeScriptModuleAnalyzer.Analyze(
            "import { createServer as boot } from 'file:///Q:/repos/ghc-proxy/src/server.ts'\nconst app = boot({})\n");
        await Assert.That(aliased.CallsOracleEntrypoint).IsTrue();
        await Assert.That(aliased.ImportedBindings.Contains("boot")).IsTrue();

        TypeScriptModuleAnalyzer.Analysis foreign = TypeScriptModuleAnalyzer.Analyze(
            "import { createServer } from 'file:///other/server.ts'\ncreateServer({})\n");
        await Assert.That(foreign.ImportsGhcProxySource).IsFalse();
        await Assert.That(foreign.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis nestedPositive = TypeScriptModuleAnalyzer.Analyze(
            importLine + "function generate() { return createServer({}) }\n");
        await Assert.That(nestedPositive.CallsOracleEntrypoint).IsTrue();

        TypeScriptModuleAnalyzer.Analysis innerFunctionShadow = TypeScriptModuleAnalyzer.Analyze(
            importLine
            + "function generate() { function createServer(options) { return options } return createServer({}) }\n");
        await Assert.That(innerFunctionShadow.ImportsGhcProxySource).IsTrue();
        await Assert.That(innerFunctionShadow.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis blockConstShadow = TypeScriptModuleAnalyzer.Analyze(
            importLine
            + "{ const createServer = (options) => options\ncreateServer({}) }\n");
        await Assert.That(blockConstShadow.ImportsGhcProxySource).IsTrue();
        await Assert.That(blockConstShadow.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis namespaceShadow = TypeScriptModuleAnalyzer.Analyze(
            "import * as server from 'file:///Q:/repos/ghc-proxy/src/server.ts'\n"
            + "function generate() { const server = { create() { return 1 } }\nserver.create() }\n");
        await Assert.That(namespaceShadow.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis namespacePositive = TypeScriptModuleAnalyzer.Analyze(
            "import * as server from 'file:///Q:/repos/ghc-proxy/src/server.ts'\nserver.createServer({})\n");
        await Assert.That(namespacePositive.CallsOracleEntrypoint).IsTrue();

        TypeScriptModuleAnalyzer.Analysis computedPositive = TypeScriptModuleAnalyzer.Analyze(
            "import * as server from 'file:///Q:/repos/ghc-proxy/src/server.ts'\nserver['createServer']({})\n");
        await Assert.That(computedPositive.CallsOracleEntrypoint).IsTrue();

        TypeScriptModuleAnalyzer.Analysis configureOnly = TypeScriptModuleAnalyzer.Analyze(
            "import { configureUpstreamRequestQueue } from 'file:///Q:/repos/ghc-proxy/src/clients/factory.ts'\n"
            + "configureUpstreamRequestQueue({ maxRetries: 0 })\n");
        await Assert.That(configureOnly.ImportsGhcProxySource).IsTrue();
        await Assert.That(configureOnly.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis wrongModule = TypeScriptModuleAnalyzer.Analyze(
            "import { createServer } from 'file:///Q:/repos/ghc-proxy/src/clients/factory.ts'\ncreateServer({})\n");
        await Assert.That(wrongModule.ImportsGhcProxySource).IsTrue();
        await Assert.That(wrongModule.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis wrongNamespaceExport = TypeScriptModuleAnalyzer.Analyze(
            "import * as server from 'file:///Q:/repos/ghc-proxy/src/server.ts'\nserver.configureUpstreamRequestQueue({})\n");
        await Assert.That(wrongNamespaceExport.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis bothImportsButConfigureCalled = TypeScriptModuleAnalyzer.Analyze(
            "import { configureUpstreamRequestQueue, createServer } from 'file:///Q:/repos/ghc-proxy/src/server.ts'\n"
            + "configureUpstreamRequestQueue({ maxRetries: 0 })\n");
        await Assert.That(bothImportsButConfigureCalled.CallsOracleEntrypoint).IsFalse();

        TypeScriptModuleAnalyzer.Analysis validationParser = TypeScriptModuleAnalyzer.Analyze(
            "import { parseResponsesPayload } from 'file:///Q:/repos/ghc-proxy/src/ingest/validation/responses.ts'\n"
            + "parseResponsesPayload({})\n");
        await Assert.That(validationParser.CallsOracleEntrypoint).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static List<string> FindManifestProblems(
        IEnumerable<(string RelativePath, string Sha256)> files,
        Dictionary<string, List<ManifestEntry>> manifests)
    {
        var failures = new List<string>();
        foreach ((string relative, string sha256) in files)
        {
            if (!manifests.TryGetValue(relative, out List<ManifestEntry>? entries))
            {
                failures.Add("missing manifest entry for " + relative);
                continue;
            }

            if (entries.Count != 1)
            {
                failures.Add("duplicate manifest entries for " + relative);
                continue;
            }

            if (!string.Equals(entries[0].Sha256, sha256, StringComparison.Ordinal))
            {
                failures.Add(relative + " " + entries[0].Manifest);
            }
        }

        return failures;
    }

    private static Dictionary<string, List<ManifestEntry>> ReadManifests(string root)
    {
        string probes = Path.Combine(root, "docs", "evidence", "0008-responses-passthrough", "probes");
        var result = new Dictionary<string, List<ManifestEntry>>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(probes, "*.out.txt").Order(StringComparer.Ordinal))
        {
            foreach (string line in File.ReadAllLines(file))
            {
                const string Prefix = "wrote ";
                if (!line.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                int marker = line.IndexOf(" sha256=", StringComparison.Ordinal);
                if (marker < 0)
                {
                    throw new InvalidOperationException("malformed manifest line: " + line);
                }

                string path = line[Prefix.Length..marker];
                string sha = line[(marker + " sha256=".Length)..].Trim();
                if (sha.Length != 64)
                {
                    throw new InvalidOperationException("malformed sha256: " + line);
                }

                if (!result.TryGetValue(path, out List<ManifestEntry>? entries))
                {
                    entries = [];
                    result[path] = entries;
                }

                entries.Add(new ManifestEntry(Path.GetFileName(file), sha));
            }
        }

        return result;
    }

    private static string FileSha256(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private sealed record ManifestEntry(string Manifest, string Sha256);
}
