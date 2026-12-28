using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorPrepareTests
{
    public static IEnumerable<string> CaseNames()
    {
        string path = ResponsesEmulatorFixture.FixturePath("prepare-cases.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (JsonElement row in document.RootElement.EnumerateArray())
        {
            yield return row.GetProperty("name").GetString()!;
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task PrepareCaseMatchesReference(string caseName, CancellationToken ct)
    {
        using JsonDocument cases = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("prepare-cases.json"), ct);
        using JsonDocument oracleDoc = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("prepare.oracle.json"), ct);
        JsonElement testCase = cases.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);
        JsonElement expected = oracleDoc.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);

        var clock = new FakeTimeProvider(ResponsesEmulatorFixture.Start);
        ResponsesEmulatorState state = ResponsesEmulatorFixture.CreateState(clock);
        ResponsesEmulatorFixture.Seed(state, testCase.TryGetProperty("seed", out JsonElement seed) ? seed : null);

        var actual = new JsonObject { ["name"] = caseName };
        try
        {
            ResponsesEmulatorPreparedRequest prepared = ResponsesEmulatorRequests.Prepare(
                ResponsesEmulatorFixture.Root(testCase.GetProperty("payload")),
                state,
                clock);
            ResponsesResponseDecoration decoration = prepared.Decoration;
            actual["ok"] = true;
            actual["upstreamPayload"] = prepared.UpstreamPayload.DeepClone();
            actual["conversation"] = prepared.Conversation.DeepClone();
            actual["previousResponseId"] = prepared.PreviousResponseId;
            actual["shouldStore"] = prepared.ShouldStore;
            actual["expandedInput"] = prepared.ExpandedInput.DeepClone();
            actual["decoration"] = new JsonObject
            {
                ["previous_response_id"] = decoration.PreviousResponseId,
                ["conversation"] = decoration.Conversation.DeepClone(),
                ["truncation"] = decoration.Truncation?.DeepClone(),
                ["store"] = decoration.Store,
                ["user"] = decoration.User,
                ["service_tier"] = decoration.ServiceTier,
            };
        }
        catch (ProxyErrorException exception)
        {
            actual["ok"] = false;
            actual["status"] = exception.Error.HttpStatus;
            actual["error"] = ResponsesEmulatorFixture.ErrorBody(exception);
        }

        await Assert.That(ResponsesEmulatorFixture.Canonical(actual))
            .IsEqualTo(ResponsesEmulatorFixture.Canonical(JsonNode.Parse(expected.GetRawText())))
            .Because(caseName);
    }

    [Test, Timeout(10_000)]
    public async Task FreshConversationIdHasConvPrefixAnd32Hex(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(ResponsesEmulatorFixture.Start);
        ResponsesEmulatorState state = ResponsesEmulatorFixture.CreateState(clock);
        using JsonDocument payload = JsonDocument.Parse("""{"model":"gpt-4.1","input":"hello"}""");
        ResponsesEmulatorPreparedRequest prepared = ResponsesEmulatorRequests.Prepare(
            ResponsesEmulatorFixture.Root(payload.RootElement),
            state,
            clock);

        await Assert.That(prepared.Conversation.Count).IsEqualTo(1);
        string? id = prepared.Conversation["id"]?.GetValue<string>();
        await Assert.That(id).IsNotNull();
        await Assert.That(ResponsesEmulatorFixture.IsGeneratedConversationId(id)).IsTrue().Because(id);
        await Assert.That(ResponsesEmulatorFixture.Canonical(prepared.Decoration.Conversation))
            .IsEqualTo(ResponsesEmulatorFixture.Canonical(prepared.Conversation));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
