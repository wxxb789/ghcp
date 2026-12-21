using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesParameterFilterTests
{
    [Test, Timeout(10_000)]
    public async Task CodexGlobMatchesStillDropTemperatureAndTopP(CancellationToken ct)
    {
        foreach (string model in new[] { "x-codex", "x-codex-mini" })
        {
            string catalog = "{\"data\":[{\"id\":\"" + model + "\",\"supported_endpoints\":[\"/responses\"],\"capabilities\":{\"supports\":{\"reasoning_effort\":[\"low\"]},\"limits\":{}}}]}";
            string body = "{\"model\":\"" + model + "\",\"input\":\"hi\",\"temperature\":0.5,\"top_p\":0.9}";
            ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, model, true, null, ct, catalog);
            string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, model, true, null, ct, catalog);
            using JsonDocument document = JsonDocument.Parse(rewritten);
            await Assert.That(document.RootElement.TryGetProperty("temperature", out _)).IsFalse().Because(model);
            await Assert.That(document.RootElement.TryGetProperty("top_p", out _)).IsFalse().Because(model);
            await Assert.That(result.Plan.Effects.Contains("responses.parameter_filter:2")).IsTrue().Because(model);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
