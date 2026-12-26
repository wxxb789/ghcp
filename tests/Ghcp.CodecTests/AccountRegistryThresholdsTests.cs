using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class AccountRegistryThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchTheContract(CancellationToken ct)
    {
        string root = AccountRegistryEvidence.Root();
        using JsonDocument literal = JsonDocument.Parse(
            await File.ReadAllBytesAsync(AccountRegistryEvidence.EvidencePath("count-thresholds.json"), ct));
        using JsonDocument oracle = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(root, AccountRegistryEvidence.Probes, "count-thresholds.oracle.json"), ct));

        await Assert.That(oracle.RootElement.GetArrayLength()).IsEqualTo(12);
        await Assert.That(JsonElement.DeepEquals(literal.RootElement, oracle.RootElement)).IsTrue()
            .Because("a lowered threshold in the committed file must fail this check");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
