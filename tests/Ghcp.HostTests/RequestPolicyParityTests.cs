using System.Text;
using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class RequestPolicyParityTests
{
    private const string ToolReferenceMessage =
        "tool_reference blocks require acceptToolReference in config.json";

    private static string ToolReferenceBody(string model, bool withTools = false) =>
        $$"""
        {"model":"{{model}}","max_tokens":16{{(withTools ? ""","tools":[{"name":"lookup","input_schema":{"type":"object"}}]""" : "")}},
         "messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1",
           "content":[{"type":"tool_reference","tool_name":"lookup"}]}]}]}
        """;

    private static string MessagesBody(string model, string extra = "") =>
        $$"""{"model":"{{model}}","max_tokens":16,"messages":[{"role":"user","content":"hi"}]{{extra}}}""";

    private static async Task<(int Status, string Body)> PostAsync(
        TestApp app,
        string path,
        string body,
        CancellationToken ct)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await app.Client.PostAsync(path, content, ct);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return ((int)response.StatusCode, Encoding.UTF8.GetString(bytes));
    }

    private static List<string> CapturedBodies(string captureDirectory, string path) =>
        ResponsesParitySupport.ReadCapture(captureDirectory)
            .Where(entry => entry.Path == path)
            .Select(static entry => entry.Body)
            .ToList();

    private static string? ReasoningEffort(string captured)
    {
        using JsonDocument document = JsonDocument.Parse(captured);
        return document.RootElement.TryGetProperty("reasoning", out JsonElement reasoning)
            && reasoning.TryGetProperty("effort", out JsonElement effort)
                ? effort.GetString()
                : null;
    }

    [Test]
    public async Task DefaultRejectsToolReference400(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-toolref-default");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                ToolReferenceBody("claude-sonnet-4.5"),
                ct);

            await Assert.That(status).IsEqualTo(400).Because(body);
            await Assert.That(body).Contains(ToolReferenceMessage);
            await Assert.That(CapturedBodies(capture, MockEndpointMap.MessagesPath).Count).IsEqualTo(0);
            await Assert.That(CapturedBodies(capture, MockEndpointMap.ResponsesPath).Count).IsEqualTo(0);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task MessagesToolReferenceForwardedWhenAccepted(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-toolref-native");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                acceptToolReference: true);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                ToolReferenceBody("claude-sonnet-4.5"),
                ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> messages = CapturedBodies(capture, MockEndpointMap.MessagesPath);
            await Assert.That(messages.Count).IsEqualTo(1);
            using JsonDocument document = JsonDocument.Parse(messages[0]);
            await Assert.That(messages[0]).Contains("\"tool_reference\"");
            await Assert.That(messages[0]).Contains("\"tool_name\":\"lookup\"");
            await Assert.That(document.RootElement.GetProperty("messages")[0]
                .GetProperty("content")[0].GetProperty("content")[0]
                .GetProperty("type").GetString()).IsEqualTo("tool_reference");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task TranslatedMessagesToResponsesFlattensAndDeclaresTool(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-toolref-translated");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                acceptToolReference: true);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                ToolReferenceBody("mock-responses-only", withTools: true),
                ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            List<string> responses = CapturedBodies(capture, MockEndpointMap.ResponsesPath);
            await Assert.That(responses.Count).IsEqualTo(1);
            using JsonDocument document = JsonDocument.Parse(responses[0]);
            await Assert.That(document.RootElement.GetProperty("tools")[0].GetProperty("name").GetString())
                .IsEqualTo("lookup");
            await Assert.That(responses[0]).Contains("[tool reference: lookup]");
            await Assert.That(responses[0]).DoesNotContain("\"tool_reference\"");
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task CountTokensAcceptsToolReferenceOnlyWhenConfigured(CancellationToken ct)
    {
        string body = ToolReferenceBody("claude-sonnet-4.5");
        await using (TestApp rejected = await HostFixture.StartAsync())
        {
            (int status, string response) = await PostAsync(rejected, "/v1/messages/count_tokens", body, ct);
            await Assert.That(status).IsEqualTo(400).Because(response);
            await Assert.That(response).Contains(ToolReferenceMessage);
        }

        await using TestApp accepted = await HostFixture.StartAsync(acceptToolReference: true);
        (int okStatus, string okBody) = await PostAsync(accepted, "/v1/messages/count_tokens", body, ct);
        await Assert.That(okStatus).IsEqualTo(200).Because(okBody);
        using JsonDocument document = JsonDocument.Parse(okBody);
        await Assert.That(document.RootElement.GetProperty("input_tokens").GetInt64()).IsGreaterThan(0);
    }

    [Test]
    public async Task MessagesThinkingEnabledUsesConfiguredEffort(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-effort-low");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                modelReasoningEfforts: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mock-responses-only"] = "low",
                });
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("mock-responses-only", ""","thinking":{"type":"enabled","budget_tokens":1024}"""),
                ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
            await Assert.That(ReasoningEffort(captured)).IsEqualTo("low").Because(captured);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task MessagesThinkingEnabledWithoutConfigUsesHigh(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-effort-high");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(captureDirectory: capture);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("mock-responses-only", ""","thinking":{"type":"enabled","budget_tokens":1024}"""),
                ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
            await Assert.That(ReasoningEffort(captured)).IsEqualTo("high").Because(captured);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task MessagesAdaptiveStaysMediumDespiteConfig(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-effort-adaptive");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                modelReasoningEfforts: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mock-responses-only"] = "low",
                },
                modelsBody: """
                    {"data":[{"id":"mock-responses-only","supported_endpoints":["/responses"],"capabilities":{"supports":{"adaptive_thinking":true,"reasoning_effort":["low","medium","high"]},"limits":{}}}]}
                    """);
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody("mock-responses-only", ""","thinking":{"type":"adaptive"}"""),
                ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
            await Assert.That(ReasoningEffort(captured)).IsEqualTo("medium").Because(captured);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task MessagesExplicitEffortWins(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-effort-explicit");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                modelReasoningEfforts: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mock-responses-only"] = "low",
                });
            (int status, string body) = await PostAsync(
                app,
                "/v1/messages",
                MessagesBody(
                    "mock-responses-only",
                    ""","thinking":{"type":"enabled","budget_tokens":1024},"output_config":{"effort":"high"}"""),
                ct);

            await Assert.That(status).IsEqualTo(200).Because(body);
            string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
            await Assert.That(ReasoningEffort(captured)).IsEqualTo("high").Because(captured);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task CompactionDropsInputBeforeLatestCompactionUpstream(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-compaction");
        string translatedCapture = HostFixture.NewTempDirectory("ghcp-0011b-compaction-translated");
        try
        {
            await using (TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                responsesApiAutoCompactInput: true))
            {
                const string body = """
                    {"model":"gpt-4.1","store":false,"input":[
                      {"type":"message","role":"user","content":"pre"},
                      {"type":"compaction","id":"c1","encrypted_content":"cipher"},
                      {"type":"message","role":"user","content":"post"}
                    ]}
                    """;
                (int status, string response) = await PostAsync(app, "/responses", body, ct);

                await Assert.That(status).IsEqualTo(200).Because(response);
                string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
                using JsonDocument document = JsonDocument.Parse(captured);
                JsonElement input = document.RootElement.GetProperty("input");
                await Assert.That(input.GetArrayLength()).IsEqualTo(2);
                await Assert.That(input[0].GetProperty("type").GetString()).IsEqualTo("compaction");
                await Assert.That(input[1].GetProperty("content").GetString()).IsEqualTo("post");
                await Assert.That(captured).DoesNotContain("\"pre\"");
            }

            await using (TestApp translated = await HostFixture.StartAsync(
                captureDirectory: translatedCapture,
                responsesApiAutoCompactInput: true))
            {
                const string translatedBody = """
                    {"model":"mock-responses-only","max_tokens":16,"messages":[
                      {"role":"user","content":"pre"},
                      {"role":"assistant","content":[
                        {"type":"thinking","thinking":"x","signature":"cm1#cipher@c1"},
                        {"type":"text","text":"post"}]},
                      {"role":"user","content":"after"}
                    ]}
                    """;
                (int status, string response) = await PostAsync(translated, "/v1/messages", translatedBody, ct);

                await Assert.That(status).IsEqualTo(200).Because(response);
                string captured = CapturedBodies(translatedCapture, MockEndpointMap.ResponsesPath).Single();
                using JsonDocument document = JsonDocument.Parse(captured);
                JsonElement input = document.RootElement.GetProperty("input");
                await Assert.That(input.GetArrayLength()).IsEqualTo(3).Because(captured);
                await Assert.That(input[0].GetProperty("type").GetString()).IsEqualTo("compaction");
                await Assert.That(captured).DoesNotContain("\"pre\"");
            }
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
            ResponsesParitySupport.DeleteDirectory(translatedCapture);
        }
    }

    [Test]
    public async Task ContextManagementInjectsThreshold50000Upstream(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-context");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                responsesApiAutoContextManagement: true,
                responsesApiContextManagementModels: ["gpt-4.1"]);
            (int status, string response) = await PostAsync(
                app,
                "/responses",
                """{"model":"gpt-4.1","store":false,"input":"hi"}""",
                ct);

            await Assert.That(status).IsEqualTo(200).Because(response);
            string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
            using JsonDocument document = JsonDocument.Parse(captured);
            JsonElement expected = JsonElement.Parse(
                """[{"type":"compaction","compact_threshold":50000}]""");
            await Assert.That(ResponsesParitySupport.CanonicalEqual(
                    document.RootElement.GetProperty("context_management"),
                    expected))
                .IsTrue()
                .Because(captured);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task CustomParameterFilterStripsConfiguredParamsPlusDefault(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-filter");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                responsesApiParameterFilters:
                [
                    new ResponsesApiParameterFilter(["gpt-*"], ["max_output_tokens"]),
                ]);
            const string body = """
                {"model":"gpt-4.1","store":false,"input":"hi","temperature":0.5,"top_p":0.9,"max_output_tokens":100}
                """;
            (int status, string response) = await PostAsync(app, "/responses", body, ct);

            await Assert.That(status).IsEqualTo(200).Because(response);
            string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
            using JsonDocument document = JsonDocument.Parse(captured);
            await Assert.That(document.RootElement.TryGetProperty("temperature", out _)).IsFalse().Because(captured);
            await Assert.That(document.RootElement.TryGetProperty("top_p", out _)).IsFalse().Because(captured);
            await Assert.That(document.RootElement.TryGetProperty("max_output_tokens", out _)).IsFalse().Because(captured);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }

    [Test]
    public async Task ReplaceDefaultTrueKeepsTopPWhileUserRemovesTemperature(CancellationToken ct)
    {
        string capture = HostFixture.NewTempDirectory("ghcp-0011b-filter-replace");
        try
        {
            await using TestApp app = await HostFixture.StartAsync(
                captureDirectory: capture,
                responsesApiParameterFilters:
                [
                    new ResponsesApiParameterFilter(["gpt-4.1"], ["temperature"]),
                ],
                responsesApiParameterFiltersReplaceDefault: true);
            const string body = """
                {"model":"gpt-4.1","store":false,"input":"hi","temperature":0.5,"top_p":0.9}
                """;
            (int status, string response) = await PostAsync(app, "/responses", body, ct);

            await Assert.That(status).IsEqualTo(200).Because(response);
            string captured = CapturedBodies(capture, MockEndpointMap.ResponsesPath).Single();
            using JsonDocument document = JsonDocument.Parse(captured);
            await Assert.That(document.RootElement.TryGetProperty("temperature", out _)).IsFalse().Because(captured);
            await Assert.That(document.RootElement.TryGetProperty("top_p", out JsonElement topP)).IsTrue().Because(captured);
            await Assert.That(topP.GetDouble()).IsEqualTo(0.9);
        }
        finally
        {
            ResponsesParitySupport.DeleteDirectory(capture);
        }
    }
}
