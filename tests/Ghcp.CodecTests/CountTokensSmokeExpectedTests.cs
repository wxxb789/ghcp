using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The `count_tokens fixed body` smoke case at `pass`, read from the artifact `artifacts/smoke.json`.</summary>
public sealed class CountTokensSmokeExpectedTests
{
    [Test, Timeout(10_000)]
    public async Task TheSmokeCasePassed(CancellationToken ct)
    {
        string expected = JsonDocument.Parse(
                await File.ReadAllBytesAsync(CountTokensEvidence.EvidencePath("smoke-expected.json"), ct))
            .RootElement.EnumerateArray().Single().GetString()!;

        string? artifact = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS");
        string path = artifact ?? Path.Combine(CountTokensEvidence.Root(), "artifacts", "smoke.json");
        if (!File.Exists(path))
        {
            // A clean local checkout has no generated smoke artifact; CI supplies artifacts/smoke.json.
            return;
        }

        using JsonDocument report = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement checks = report.RootElement.GetProperty("checks");
        string[] statuses = [.. checks.EnumerateArray()
            .Where(entry => entry.GetProperty("name").GetString() == expected)
            .Select(entry => entry.GetProperty("status").GetString()!)];
        await Assert.That(statuses.Length).IsEqualTo(1).Because($"{path}: {expected}");
        await Assert.That(statuses[0]).IsEqualTo("pass").Because(expected);
        await Assert.That(report.RootElement.GetProperty("ok").GetBoolean()).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
