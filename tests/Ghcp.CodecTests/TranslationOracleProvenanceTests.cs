using System.Text.Json;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

public sealed class TranslationOracleProvenanceTests
{
    [Test, Timeout(10_000)]
    public async Task ManifestsCoverEveryFixture(CancellationToken ct)
    {
        string root = RepoRoot();
        Dictionary<string, string> claims = ManifestFiles(root);
        string[] required =
        [
            .. Paths(root, Codec + "/AnthropicToChat").Where(path => Path.GetFileName(path) != "ir-union-members.json"),
            .. Paths(root, Codec + "/WireSelection"),
            .. Paths(root, Codec + "/JsJson"),
            .. Paths(root, Codec + "/Corpus/messages/synthetic", "*.oracle.*"),
            .. Paths(root, "bench/scenarios/s5"),
            Codec + "/ModelResolution/claude-family.oracle.json",
            Probes + "/aot-rows.json",
            Probes + "/count-thresholds.oracle.json",
            Probes + "/generators.check.json",
            Probes + "/mutation-plan.json",
        ];
        foreach (string file in required)
        {
            await Assert.That(claims.ContainsKey(file)).IsTrue().Because(file);
        }

        foreach ((string file, string sha256) in claims.Where(pair => !pair.Key.StartsWith(Host + "/", StringComparison.Ordinal)))
        {
            await Assert.That(Sha256(Path.Combine(root, file))).IsEqualTo(sha256).Because(file);
        }
    }

    [Test, Timeout(10_000)]
    public async Task GeneratorsCallThePinnedReference(CancellationToken ct)
    {
        string root = RepoRoot();
        using JsonDocument report = FixtureJson.ReadDocument(Path.Combine(root, Probes, "generators.check.json"));
        var sources = Paths(root, Probes, "*.ts").Select(Path.GetFileName).OfType<string>()
            .Where(name => name.StartsWith("generate-", StringComparison.Ordinal) || name.StartsWith("parse-", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var entryPoints = new HashSet<string>(StringComparer.Ordinal)
        {
            "createServer", "createMessagesViaChatCompletionsStrategy", "AnthropicStreamTranslator", "parseAnthropicMessagesPayload",
        };

        foreach (JsonElement node in report.RootElement.EnumerateArray())
        {
            string file = node.GetProperty("file").GetString()!;
            await Assert.That(sources.Remove(file)).IsTrue().Because(file);
            // The probe pin hashes LF-normalized text: `check-generators.ts` records the same form, so
            // the pin holds on a CRLF worktree and on an LF CI checkout alike.
            await Assert.That(Sha256Text(Path.Combine(root, Probes, file)))
                .IsEqualTo(node.GetProperty("sha256").GetString())
                .Because(file);
            HashSet<string> imports = Strings(node.GetProperty("imports"));
            HashSet<string> calls = Strings(node.GetProperty("calls"));
            if (file == "generate-js-json.ts")
            {
                await Assert.That(calls.IsSupersetOf(["String", "JSON.stringify"])).IsTrue().Because(file);
            }
            else if (file.StartsWith("parse-", StringComparison.Ordinal))
            {
                await Assert.That(imports.IsSupersetOf(["mdast-util-from-markdown", "mdast-util-gfm"])).IsTrue().Because(file);
                string[] expected = file switch
                {
                    "parse-aot-rows.ts" => ["docs/design/aot-and-dependencies.md"],
                    "parse-matrix-rows.ts" => ["docs/anthropic-translation-matrix.md"],
                    "parse-mutation-plan.ts" => ["goals/" + Goal + ".md", "docs/evidence/" + Goal + ".md"],
                    _ => throw new InvalidDataException($"Unexpected document parser {file}"),
                };
                await Assert.That(Strings(node.GetProperty("inputs")).SetEquals(expected)).IsTrue().Because(file);
            }
            else
            {
                await Assert.That(imports.Any(specifier => specifier.StartsWith("ghc-proxy/src/", StringComparison.Ordinal))).IsTrue().Because(file);
                await Assert.That(calls.Overlaps(entryPoints)).IsTrue().Because(file);
            }
        }

        await Assert.That(sources.Count).IsEqualTo(0).Because(string.Join(", ", sources));
    }

    [Test, Timeout(10_000)]
    public async Task RegenerationIsByteStable(CancellationToken ct)
    {
        using JsonDocument report = FixtureJson.ReadDocument(Path.Combine(RepoRoot(), Probes, "regenerate.json"));
        JsonElement record = report.RootElement;
        await Assert.That(record.GetProperty("ghcProxyCommit").GetString()).IsEqualTo(PinnedCommit);
        await Assert.That(record.GetProperty("differences").GetArrayLength()).IsEqualTo(0);
        string[] docCommands = ["parse-aot-rows.ts", "parse-matrix-rows.ts", "parse-mutation-plan.ts"];
        HashSet<string> actual = Strings(record.GetProperty("commands"));
        await Assert.That(actual.IsSupersetOf(docCommands.Select(file => $"bun {Probes}/{file}"))).IsTrue();
    }

    private static HashSet<string> Strings(JsonElement array) =>
        array.EnumerateArray().Select(value => value.GetString()!).ToHashSet(StringComparer.Ordinal);
}
