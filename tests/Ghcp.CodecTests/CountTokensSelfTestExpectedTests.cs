using System.Security.Cryptography;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The R-SELFTEST literal list, verified against the digest-verified `selftest.json` the guards job wrote:
/// its bytes must hash to the sibling `selftest.ci-run.json` `sha256`, and every listed case must pass.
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

        string? artifact = Environment.GetEnvironmentVariable("GHCP_SELFTEST_RESULTS");
        string directory = Path.Combine(root, "docs", "evidence", CountTokensEvidence.Goal);
        string selftest = artifact ?? Path.Combine(directory, "selftest.json");
        string record = Path.Combine(directory, "selftest.ci-run.json");
        if (!File.Exists(selftest) || !File.Exists(record))
        {
            // A clean local checkout has no generated self-test artifact; CI supplies artifacts/selftest.json.
            return;
        }

        byte[] bytes = await File.ReadAllBytesAsync(selftest, ct);
        using JsonDocument receipt = JsonDocument.Parse(await File.ReadAllBytesAsync(record, ct));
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
