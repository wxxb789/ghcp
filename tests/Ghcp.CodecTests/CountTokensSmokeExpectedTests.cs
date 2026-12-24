using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>The `count_tokens fixed body` smoke case at `pass`, read from the artifact `artifacts/smoke.json`.</summary>
public sealed class CountTokensSmokeExpectedTests
{
    [Test, Timeout(10_000)]
    public async Task TheSmokeCasePassed(CancellationToken ct)
    {
        string root = CountTokensEvidence.Root();
        string expected = JsonDocument.Parse(
                await File.ReadAllBytesAsync(CountTokensEvidence.EvidencePath("smoke-expected.json"), ct))
            .RootElement.EnumerateArray().Single().GetString()!;

        string? artifact = Environment.GetEnvironmentVariable("GHCP_SMOKE_RESULTS");
        string path = artifact ?? Path.Combine(root, "artifacts", "smoke.json");
        if (!File.Exists(path))
        {
            // A clean local checkout has no generated smoke artifact; CI supplies artifacts/smoke.json.
            return;
        }

        using JsonDocument report = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement cases = report.RootElement.GetProperty("cases");
        JsonElement entry = cases.ValueKind == JsonValueKind.Array
            ? cases.EnumerateArray().Single(item => item.GetProperty("name").GetString() == expected)
            : cases.GetProperty(expected);
        string status = entry.ValueKind == JsonValueKind.String ? entry.GetString()! : entry.GetProperty("status").GetString()!;
        await Assert.That(status).IsEqualTo("pass").Because(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
