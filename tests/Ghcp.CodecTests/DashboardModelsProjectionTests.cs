using System.Text;
using System.Text.Json;
using Ghcp.Features.DashboardModels;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelsList;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardModelsProjectionTests
{
    private static async Task<(JsonDocument Document, CopilotModel[] Models)> LoadAsync()
    {
        JsonDocument document = await ObservabilityEvidence.FixtureJsonAsync(
            ObservabilityEvidence.ModelsFixtures + "/models-cases.json", CancellationToken.None);
        CopilotModel[] models = document.RootElement.GetProperty("models").EnumerateArray()
            .Select(ParseModel)
            .ToArray();
        return (document, models);
    }

    private static CopilotModel ParseModel(JsonElement element)
    {
        string wrapped = """{"data":[""" + element.GetRawText() + "]}";
        CopilotModelsResponse response = JsonSerializer.Deserialize(
            wrapped,
            CopilotModelsJsonContext.Default.CopilotModelsResponse)!;
        return response.Data!.Single()!;
    }

    private static JsonElement Case(JsonDocument document, string name)
    {
        foreach (JsonElement item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (item.GetProperty("name").GetString() == name)
            {
                return item;
            }
        }

        throw new InvalidOperationException("missing case " + name);
    }

    private static string Serialize(DashboardModel model) =>
        JsonSerializer.Serialize(model, DashboardModelsJsonContext.Default.DashboardModel);

    [Test]
    public async Task BillingNormalizationAndLongContextMatchCase(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            JsonElement row = Case(document, "billing-normalization-long-context");
            DashboardModel model = DashboardModelProjection.Project(models[row.GetProperty("modelIndex").GetInt32()], false);
            using JsonDocument actual = JsonDocument.Parse(Serialize(model));
            JsonElement expectedBilling = row.GetProperty("expected").GetProperty("billing");
            await Assert.That(JsonElement.DeepEquals(actual.RootElement.GetProperty("upstream").GetProperty("billing"), expectedBilling)).IsTrue()
                .Because(actual.RootElement.GetRawText());
            await Assert.That(JsonElement.DeepEquals(actual.RootElement.GetProperty("effective"), row.GetProperty("expected").GetProperty("effective"))).IsTrue();
        }
    }

    [Test]
    public async Task MalformedBillingOmitted(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            foreach (string name in new[] { "malformed-billing", "negative-billing" })
            {
                JsonElement row = Case(document, name);
                DashboardModel model = DashboardModelProjection.Project(models[row.GetProperty("modelIndex").GetInt32()], false);
                using JsonDocument actual = JsonDocument.Parse(Serialize(model));
                await Assert.That(actual.RootElement.GetProperty("upstream").TryGetProperty("billing", out _)).IsFalse().Because(name);
            }
        }
    }

    [Test]
    public async Task ImageOnlyDefaultMessagesUnavailable(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            JsonElement row = Case(document, "image-only-messages-unavailable");
            DashboardModel model = DashboardModelProjection.Project(models[row.GetProperty("modelIndex").GetInt32()], false);
            JsonElement expected = row.GetProperty("expected");
            await Assert.That(model.Effective.DefaultMessagesStrategy).IsEqualTo(expected.GetProperty("defaultMessagesStrategy").GetString());
            await Assert.That(model.Effective.DefaultResponsesStrategy).IsNull();
            await Assert.That(model.Effective.ToolCalls).IsEqualTo(expected.GetProperty("toolCalls").GetBoolean());
        }
    }

    [Test]
    public async Task BridgeStrategyUsesFallbackOption(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            foreach (string name in new[] { "bridge-strategy", "bridge-strategy-disabled" })
            {
                JsonElement row = Case(document, name);
                bool fallback = row.GetProperty("responsesChatCompletionsFallback").GetBoolean();
                DashboardModel model = DashboardModelProjection.Project(models[row.GetProperty("modelIndex").GetInt32()], fallback);
                JsonElement expected = row.GetProperty("expected");
                await Assert.That(model.Effective.DefaultMessagesStrategy).IsEqualTo(expected.GetProperty("defaultMessagesStrategy").GetString());
                await Assert.That(model.Effective.DefaultResponsesStrategy).IsEqualTo(expected.GetProperty("defaultResponsesStrategy").GetString()).Because(name);
            }
        }
    }

    [Test]
    public async Task SparseMetadataPreservesNullAndOmitsAbsent(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            JsonElement row = Case(document, "sparse-metadata");
            DashboardModel model = DashboardModelProjection.Project(models[row.GetProperty("modelIndex").GetInt32()], false);
            using JsonDocument actual = JsonDocument.Parse(Serialize(model));
            JsonElement root = actual.RootElement;
            await Assert.That(root.GetProperty("id").GetString()).IsEqualTo("sparse");
            await Assert.That(root.GetProperty("vendor").ValueKind).IsEqualTo(JsonValueKind.Null);
            foreach (string omitted in row.GetProperty("expected").GetProperty("omitted").EnumerateArray().Select(item => item.GetString()!))
            {
                await Assert.That(root.TryGetProperty(omitted, out _)).IsFalse().Because(omitted);
            }

            await Assert.That(root.GetProperty("upstream").GetProperty("capabilities").GetProperty("limits").GetRawText()).IsEqualTo("{}");
            await Assert.That(root.GetProperty("upstream").GetProperty("capabilities").GetProperty("supports").GetRawText()).IsEqualTo("{}");
        }
    }

    [Test]
    public async Task UpstreamAndEffectiveAreSeparated(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            DashboardModel model = DashboardModelProjection.Project(models[0], false);
            using JsonDocument actual = JsonDocument.Parse(Serialize(model));
            JsonElement upstream = actual.RootElement.GetProperty("upstream");
            JsonElement effective = actual.RootElement.GetProperty("effective");
            await Assert.That(upstream.TryGetProperty("endpoints", out _)).IsTrue();
            await Assert.That(upstream.TryGetProperty("capabilities", out _)).IsTrue();
            await Assert.That(effective.TryGetProperty("endpoints", out _)).IsFalse();
            await Assert.That(effective.TryGetProperty("chatTokenParameter", out JsonElement chatToken)).IsTrue();
            await Assert.That(chatToken.GetString()).IsEqualTo("max_completion_tokens");
            await Assert.That(effective.GetProperty("responsesParameterFilters").GetArrayLength()).IsEqualTo(0);
            await Assert.That(effective.GetProperty("contextManagement").GetBoolean()).IsFalse();
        }
    }

    [Test]
    public async Task StructuredOutputGatesFollowQuirks(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            JsonElement blockedRow = Case(document, "structured-output-blocked");
            DashboardModel blocked = DashboardModelProjection.Project(models[blockedRow.GetProperty("modelIndex").GetInt32()], false);
            await Assert.That(blocked.Effective.NativeStructuredOutput).IsFalse();
            await Assert.That(blocked.Effective.MessagesStructuredOutput).IsFalse();
            await Assert.That(blocked.Effective.DefaultMessagesStrategy).IsEqualTo("native-messages");

            JsonElement allowedRow = Case(document, "structured-output-allowed");
            DashboardModel allowed = DashboardModelProjection.Project(models[allowedRow.GetProperty("modelIndex").GetInt32()], false);
            await Assert.That(allowed.Effective.NativeStructuredOutput).IsTrue();
            await Assert.That(allowed.Effective.MessagesStructuredOutput).IsTrue();
            await Assert.That(allowed.Effective.DefaultMessagesStrategy).IsEqualTo("native-messages");
        }
    }

    [Test]
    public async Task AllowlistedCapabilitiesLimitsVisionAndPolicyMatchCase(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            JsonElement capabilitiesCase = document.RootElement.GetProperty("capabilitiesCase");
            DashboardModel model = DashboardModelProjection.Project(models[capabilitiesCase.GetProperty("modelIndex").GetInt32()], false);
            using JsonDocument actual = JsonDocument.Parse(Serialize(model));
            JsonElement expected = capabilitiesCase.GetProperty("expected");
            JsonElement upstream = actual.RootElement.GetProperty("upstream");
            await Assert.That(JsonElement.DeepEquals(upstream.GetProperty("endpoints"), expected.GetProperty("endpoints"))).IsTrue();
            await Assert.That(JsonElement.DeepEquals(upstream.GetProperty("capabilities"), expected.GetProperty("capabilities"))).IsTrue()
                .Because(upstream.GetProperty("capabilities").GetRawText());
            await Assert.That(JsonElement.DeepEquals(upstream.GetProperty("policy"), expected.GetProperty("policy"))).IsTrue();
        }
    }

    [Test]
    public async Task ModelsListBytesAreUnchanged(CancellationToken ct)
    {
        (JsonDocument document, _) = await LoadAsync();
        using (document)
        {
            JsonElement listCase = document.RootElement.GetProperty("modelsListBytesCase");
            CopilotModel model = ParseModel(listCase.GetProperty("model"));
            byte[] actual = ModelsListProjection.Build([model]);
            string expected = listCase.GetProperty("expected").GetString()!;
            await Assert.That(Encoding.UTF8.GetString(actual)).IsEqualTo(expected);
        }
    }

    [Test]
    public async Task ModelsListV1AliasBytesAreUnchanged(CancellationToken ct)
    {
        (JsonDocument document, _) = await LoadAsync();
        using (document)
        {
            JsonElement listCase = document.RootElement.GetProperty("modelsListBytesCase");
            CopilotModel model = ParseModel(listCase.GetProperty("model"));
            byte[] legacy = ModelsListProjection.Build([model]);
            byte[] v1 = ModelsListProjection.Build([model]);
            await Assert.That(v1.AsSpan().SequenceEqual(legacy)).IsTrue();
            await Assert.That(Encoding.UTF8.GetString(v1)).IsEqualTo(listCase.GetProperty("expected").GetString());
        }
    }

    [Test]
    public async Task UnknownFieldsAreTolerated(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            JsonElement row = Case(document, "unknown-fields-tolerated");
            DashboardModel model = DashboardModelProjection.Project(models[row.GetProperty("modelIndex").GetInt32()], false);
            JsonElement expected = row.GetProperty("expected");
            await Assert.That(model.Id).IsEqualTo(expected.GetProperty("id").GetString());
            await Assert.That(model.Effective.ToolCalls).IsEqualTo(expected.GetProperty("toolCalls").GetBoolean());
            await Assert.That(model.Effective.DefaultMessagesStrategy).IsEqualTo(expected.GetProperty("defaultMessagesStrategy").GetString());
        }
    }

    [Test]
    public async Task StrategyMappingFixtureMatchesEveryCase(CancellationToken ct)
    {
        (JsonDocument document, CopilotModel[] models) = await LoadAsync();
        using (document)
        {
            foreach (JsonElement row in document.RootElement.GetProperty("cases").EnumerateArray())
            {
                string name = row.GetProperty("name").GetString()!;
                if (!row.GetProperty("expected").TryGetProperty("defaultMessagesStrategy", out JsonElement expectedMessages))
                {
                    continue;
                }

                bool fallback = row.GetProperty("responsesChatCompletionsFallback").GetBoolean();
                DashboardModel model = DashboardModelProjection.Project(models[row.GetProperty("modelIndex").GetInt32()], fallback);
                await Assert.That(model.Effective.DefaultMessagesStrategy).IsEqualTo(expectedMessages.GetString()).Because(name);
                if (row.GetProperty("expected").TryGetProperty("defaultResponsesStrategy", out JsonElement expectedResponses))
                {
                    await Assert.That(model.Effective.DefaultResponsesStrategy).IsEqualTo(expectedResponses.GetString()).Because(name);
                }
            }
        }
    }
}
