using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// 0007c's own provenance: every generated boundary fixture is claimed by exactly one entry of its
/// manifest with a matching sha256, and the probes declare their inputs and their generator closures.
/// </summary>
public sealed class NumberHardeningProvenanceTests
{
    [Test, Timeout(10_000)]
    public async Task BoundaryManifestsClaimEveryFile(CancellationToken ct)
    {
        using JsonDocument manifest = NumberHardeningFiles.Read(
            $"{NumberHardeningFiles.ProbeRoot}/generate-validator-boundaries.manifest.json");
        var claimed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement entry in manifest.RootElement.EnumerateArray())
        {
            string path = entry.GetProperty("path").GetString()!;
            await Assert.That(claimed.TryAdd(path, entry.GetProperty("sha256").GetString()!)).IsTrue().Because($"duplicate {path}");
        }

        string[] directories = NumberHardeningFiles.BoundaryDirectories();
        var files = directories
            .SelectMany(NumberHardeningFiles.Files)
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
        await Assert.That(files.Length).IsEqualTo(143 * 4);
        foreach (string file in files)
        {
            await Assert.That(claimed.TryGetValue(file, out string? sha256)).IsTrue().Because($"unclaimed {file}");
            await Assert.That(NumberHardeningFiles.Sha256(file)).IsEqualTo(sha256!.ToLowerInvariant()).Because(file);
        }

        await Assert.That(claimed.Keys.All(path => files.Contains(path, StringComparer.Ordinal)))
            .IsTrue()
            .Because("the manifest claims a file outside the boundary trees");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ProbesDeclareTheirInputsAndGenerators(CancellationToken ct)
    {
        using JsonDocument parser = NumberHardeningFiles.Read(
            $"{NumberHardeningFiles.ProbeRoot}/parse-mutation-plan.manifest.json");
        string inputs = string.Join(
            ",",
            parser.RootElement.GetProperty("inputs").EnumerateArray()
                .Select(entry => entry.GetProperty("path").GetString()!)
                .Order(StringComparer.Ordinal));
        await Assert.That(inputs).IsEqualTo(
            "docs/evidence/0007c-rewriter-number-hardening.md,goals/0007c-rewriter-number-hardening.md");
        foreach (JsonElement entry in parser.RootElement.GetProperty("inputs").EnumerateArray())
        {
            string path = entry.GetProperty("path").GetString()!;
            await Assert.That(NumberHardeningFiles.Sha256(path)).IsEqualTo(entry.GetProperty("sha256").GetString()!).Because(path);
        }

        string outputs = string.Join(
            ",",
            parser.RootElement.GetProperty("outputs").EnumerateArray()
                .Select(entry => entry.GetProperty("path").GetString()!)
                .Order(StringComparer.Ordinal));
        await Assert.That(outputs).IsEqualTo(
            $"{NumberHardeningFiles.ProbeRoot}/count-thresholds.oracle.json,{NumberHardeningFiles.ProbeRoot}/mutation-plan.json");
        foreach (JsonElement entry in parser.RootElement.GetProperty("outputs").EnumerateArray())
        {
            string path = entry.GetProperty("path").GetString()!;
            await Assert.That(NumberHardeningFiles.Sha256(path)).IsEqualTo(entry.GetProperty("sha256").GetString()!).Because(path);
        }

        await Assert.That(parser.RootElement.GetProperty("pinnedCommit").GetString()).IsEqualTo("ee0b3d5");

        using JsonDocument probes = NumberHardeningFiles.Read($"{NumberHardeningFiles.ProbeRoot}/generators.check.json");
        int generators = 0;
        int parsers = 0;
        foreach (JsonElement report in probes.RootElement.EnumerateArray())
        {
            string file = report.GetProperty("file").GetString()!;
            string[] imports = [.. report.GetProperty("imports").EnumerateArray().Select(value => value.GetString()!)];
            await Assert.That(NumberHardeningFiles.Sha256($"{NumberHardeningFiles.ProbeRoot}/{file}"))
                .IsEqualTo(report.GetProperty("sha256").GetString()!)
                .Because(file);
            if (report.GetProperty("kind").GetString() == "markdown")
            {
                parsers++;
                await Assert.That(imports).Contains("mdast-util-from-markdown").Because(file);
                await Assert.That(imports).Contains("mdast-util-gfm").Because(file);
            }
            else
            {
                generators++;
                await Assert.That(imports.Any(import => import.StartsWith("ghc-proxy/src/", StringComparison.Ordinal)))
                    .IsTrue()
                    .Because($"{file} must import the pinned reference");
            }
        }

        await Assert.That(generators).IsEqualTo(1);
        await Assert.That(parsers).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
