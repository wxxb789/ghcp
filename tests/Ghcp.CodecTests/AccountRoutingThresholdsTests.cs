using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The committed thresholds the CI capture step reads equal the parsed contract table entry for entry.</summary>
public sealed class AccountRoutingThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchTheContract(CancellationToken ct)
    {
        string root = AccountRoutingEvidence.Root();
        using JsonDocument literal = JsonDocument.Parse(
            await File.ReadAllBytesAsync(AccountRoutingEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(root, AccountRoutingEvidence.Probes, "count-thresholds.oracle.json"), ct));

        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(7);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
