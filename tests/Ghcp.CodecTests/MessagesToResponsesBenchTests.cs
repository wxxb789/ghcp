using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>S6: the translated Messages -&gt; Responses scenario and the two smoke cases it serves.</summary>
public sealed class MessagesToResponsesBenchTests
{
    private static string Scenario(string file) =>
        MessagesToResponsesEvidence.Path("bench/scenarios/s6/" + file);

    [Test, Timeout(10_000)]
    public async Task ScenarioFixtureIsConsistent(CancellationToken ct)
    {
        foreach (string file in new[]
                 {
                     "request.json",
                     "response.sse",
                     "upstream.responses.json",
                     "upstream.responses.oracle.json",
                     "upstream.responses.meta.json",
                     "client.messages.sse",
                 })
        {
            await Assert.That(File.Exists(Scenario(file))).IsTrue().Because(file);
        }

        using JsonDocument request = JsonDocument.Parse(await File.ReadAllBytesAsync(Scenario("request.json"), ct));
        await Assert.That(request.RootElement.GetProperty("stream").GetBoolean()).IsTrue();
        string body = await File.ReadAllTextAsync(Scenario("upstream.responses.json"), ct);
        await Assert.That(body.Contains("\"input\":", StringComparison.Ordinal)).IsTrue().Because("translated input");
        await Assert.That(body.Contains("\"phase\"", StringComparison.Ordinal)).IsFalse().Because("op 8 strips phase");

        string client = await File.ReadAllTextAsync(Scenario("client.messages.sse"), ct);
        await Assert.That(client.StartsWith("event: message_start", StringComparison.Ordinal)).IsTrue();

        using JsonDocument scenarios = JsonDocument.Parse(
            await File.ReadAllBytesAsync(MessagesToResponsesEvidence.Path("bench/scenarios/scenarios.json"), ct));
        JsonElement row = scenarios.RootElement.GetProperty("scenarios").EnumerateArray()
            .Single(entry => entry.GetProperty("id").GetString() == "S6");
        await Assert.That(row.GetProperty("response").GetString()).IsEqualTo("s6/response.sse");
        await Assert.That(row.TryGetProperty("stage", out _)).IsFalse().Because("all scenarios are post-parity since 0022");
        await Assert.That(row.GetProperty("upstream_wire").GetString()).IsEqualTo("copilot-responses");
    }

    [Test, Timeout(10_000)]
    public async Task SmokeRunsTheTranslatedResponsesCell(CancellationToken ct)
    {
        string smokePath = MessagesToResponsesEvidence.Path("artifacts/smoke.json");
        if (!File.Exists(smokePath))
        {
            return;
        }

        using JsonDocument smoke = JsonDocument.Parse(await File.ReadAllBytesAsync(smokePath, ct));
        var cases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement check in smoke.RootElement.GetProperty("checks").EnumerateArray())
        {
            cases[check.GetProperty("name").GetString()!] = check.GetProperty("status").GetString()!;
        }

        // The gate's `smoke` check owns the run that wrote this artifact, and `test` runs before it,
        // so an artifact without these rows fails here rather than silently proving nothing.
        foreach (string name in new[]
                 {
                     "messages-responses-only-translated",
                     "messages-chat-responses-translated",
                     "messages-responses-only-translated-upstream-body",
                     "messages-chat-responses-translated-upstream-body",
                 })
        {
            await Assert.That(cases.TryGetValue(name, out string? status) ? status : "missing")
                .IsEqualTo("pass")
                .Because(name);
        }
    }
}
