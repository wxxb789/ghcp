using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The R-SELFTEST literal list, verified against the digest-verified self-test artifact: in CI the pair is
/// `artifacts/selftest.json` plus `artifacts/selftest.ci-run.json` (or `GHCP_SELFTEST_RESULTS` plus that
/// receipt), and this goal's committed evidence pair is the fallback for a local clean checkout. Every listed
/// case must pass in the artifact whose bytes the receipt's SHA-256 describes.
/// </summary>
public sealed class CountTokensSelfTestExpectedTests
{
    [Test, Timeout(10_000)]
    public async Task EveryListedCasePassed(CancellationToken ct)
    {
        string root = CountTokensEvidence.Root();
        string[] expected = [.. JsonDocument.Parse(
                await File.ReadAllBytesAsync(CountTokensEvidence.EvidencePath("selftest-expected.json"), ct))
            .RootElement.EnumerateArray().Select(static item => item.GetString()!)];
        await Assert.That(expected.Length).IsEqualTo(6);

        string ciDirectory = Path.Combine(root, "artifacts");
        string evidenceDirectory = Path.Combine(root, "docs", "evidence", CountTokensEvidence.Goal);
        string? artifact = Environment.GetEnvironmentVariable("GHCP_SELFTEST_RESULTS");
        string ciResults = Path.Combine(ciDirectory, "selftest.json");
        string ciRecord = Path.Combine(ciDirectory, "selftest.ci-run.json");
        if (TranslationEvidenceCases.SelfTestRequired)
        {
            await Assert.That(File.Exists(artifact ?? ciResults)).IsTrue()
                .Because("CI must supply the live self-test artifact, not the committed fallback");
            await Assert.That(File.Exists(ciRecord)).IsTrue()
                .Because("the live self-test receipt must accompany the artifact");
        }
        // A receipt without the bytes it describes is a broken upload and fails. The reverse is the local gate,
        // which writes artifacts/selftest.json and no receipt, so that case falls back to the committed CI pair.
        await Assert.That(!File.Exists(ciRecord) || File.Exists(ciResults)).IsTrue()
            .Because($"{ciRecord} must not arrive without {ciResults}");
        (string SelfTest, string Record) chosen =
            artifact is not null && File.Exists(Path.Combine(ciDirectory, "selftest.ci-run.json"))
                ? (artifact, Path.Combine(ciDirectory, "selftest.ci-run.json"))
                : File.Exists(ciResults) && File.Exists(ciRecord)
                    ? (ciResults, ciRecord)
                    : (Path.Combine(evidenceDirectory, "selftest.json"), Path.Combine(evidenceDirectory, "selftest.ci-run.json"));
        if (!File.Exists(chosen.SelfTest) || !File.Exists(chosen.Record))
        {
            // A clean local checkout has no generated self-test artifact; CI supplies artifacts/selftest.json.
            return;
        }

        byte[] bytes = await File.ReadAllBytesAsync(chosen.SelfTest, ct);
        using JsonDocument receipt = JsonDocument.Parse(await File.ReadAllBytesAsync(chosen.Record, ct));
        JsonElement receiptRoot = receipt.RootElement;
        await Assert.That(receiptRoot.GetProperty("job").GetString()).IsEqualTo("guards");
        await Assert.That(receiptRoot.GetProperty("suite").GetString()).IsEqualTo("self-test");
        await Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)))
            .IsEqualTo(receiptRoot.GetProperty("sha256").GetString())
            .Because("the recorded digest must describe the bytes this test read");

        using JsonDocument results = JsonDocument.Parse(bytes);
        var cases = results.RootElement.GetProperty("cases").EnumerateArray()
            .ToDictionary(
                static item => item.GetProperty("name").GetString()!,
                static item => item.GetProperty("passed").GetBoolean(),
                StringComparer.Ordinal);
        string[] failures = [.. expected.Where(name => !cases.TryGetValue(name, out bool passed) || !passed)];
        await Assert.That(failures).IsEmpty().Because(string.Join(Environment.NewLine, failures));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
