using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.ResponsesEmulator;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorDecorateTests
{
    public static IEnumerable<string> CaseNames()
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ResponsesEmulatorFixture.FixturePath("decorate-cases.json")));
        foreach (JsonElement row in document.RootElement.EnumerateArray())
        {
            yield return row.GetProperty("name").GetString()!;
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task CaseMatchesReference(string caseName, CancellationToken ct)
    {
        using JsonDocument cases = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("decorate-cases.json"), ct);
        using JsonDocument oracleDoc = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("decorate.oracle.json"), ct);
        JsonElement testCase = cases.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);
        JsonElement expected = oracleDoc.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);

        var clock = new FakeTimeProvider(ResponsesEmulatorFixture.Start);
        ResponsesEmulatorState state = ResponsesEmulatorFixture.CreateState(clock);
        ResponsesEmulatorFixture.Seed(state, testCase.TryGetProperty("seed", out JsonElement seed) ? seed : null);

        var actualSteps = new JsonArray();
        var decoratedByIndex = new Dictionary<int, JsonObject>();
        int index = 0;
        foreach (JsonElement step in testCase.GetProperty("steps").EnumerateArray())
        {
            string op = step.GetProperty("op").GetString()!;
            var result = new JsonObject { ["op"] = op };
            switch (op)
            {
                case "convert":
                    {
                        state.Clear();
                        var seeded = new JsonObject
                        {
                            ["id"] = "resp_convert",
                            ["output"] = JsonNode.Parse(step.GetProperty("output").GetRawText()),
                        };
                        state.SetResponse(seeded);
                        state.SetInputItems("resp_convert", new JsonArray());
                        using JsonDocument payload = JsonDocument.Parse("""{"model":"gpt-4.1","previous_response_id":"resp_convert"}""");
                        ResponsesEmulatorPreparedRequest prepared = ResponsesEmulatorRequests.Prepare(
                            ResponsesEmulatorFixture.Root(payload.RootElement),
                            state,
                            clock);
                        result["converted"] = prepared.UpstreamPayload["input"]?.DeepClone();
                        break;
                    }
                case "delete":
                    {
                        string id = step.GetProperty("id").GetString()!;
                        result["deleted"] = state.DeleteResponse(id);
                        break;
                    }
                case "persistRaw":
                    {
                        JsonObject rawResponse = ResponsesEmulatorFixture.ParseObject(step.GetProperty("response"));
                        JsonArray input = ResponsesEmulatorFixture.ParseArray(step.GetProperty("effectiveInput"));
                        ResponsesEmulatorRequests.Persist(state, rawResponse, input);
                        result["stored"] = true;
                        break;
                    }
                default:
                    {
                        JsonElement payloadElement = step.GetProperty("payload");
                        ResponsesEmulatorPreparedRequest prepared = ResponsesEmulatorRequests.Prepare(
                            ResponsesEmulatorFixture.Root(payloadElement),
                            state,
                            clock);
                        string servedModel = step.GetProperty("servedModel").GetString()!;
                        ResponsesResponseDecoration decoration = prepared.Decoration with { Model = servedModel };
                        JsonObject response = ResponsesEmulatorFixture.ParseObject(step.GetProperty("response"));
                        response["model"] = servedModel;
                        JsonObject decorated = decoration.Decorate(response);
                        response["model"] = "mutated-source";
                        response["output"] = new JsonArray();
                        if (op == "persist" && prepared.ShouldStore)
                        {
                            JsonArray effectiveInput = step.TryGetProperty("effectiveInput", out JsonElement explicitInput)
                                ? ResponsesEmulatorFixture.ParseArray(explicitInput)
                                : (JsonArray)prepared.UpstreamPayload["input"]!.DeepClone();
                            ResponsesEmulatorRequests.Persist(state, decorated, effectiveInput);
                        }

                        result["decorated"] = decorated.DeepClone();
                        decoratedByIndex[index] = decorated;
                        break;
                    }
            }

            ResponsesEmulatorJson.Add(actualSteps, result);
            index++;
        }

        var actual = new JsonObject
        {
            ["name"] = caseName,
            ["steps"] = actualSteps,
        };
        if (testCase.TryGetProperty("final", out JsonElement finalQueries))
        {
            var final = new JsonArray();
            foreach (JsonElement query in finalQueries.EnumerateArray())
            {
                string text = query.GetString()!;
                ResponsesEmulatorJson.Add(final, new JsonObject
                {
                    ["query"] = text,
                    ["value"] = EvaluateQuery(state, text, decoratedByIndex),
                });
            }

            actual["final"] = final;
        }

        await Assert.That(ResponsesEmulatorFixture.Canonical(actual))
            .IsEqualTo(ResponsesEmulatorFixture.Canonical(JsonNode.Parse(expected.GetRawText())))
            .Because(caseName);
    }

    private static JsonNode? EvaluateQuery(
        ResponsesEmulatorState state,
        string query,
        Dictionary<int, JsonObject> decoratedByIndex)
    {
        string[] parts = query.Split(':');
        string kind = parts[0];
        switch (kind)
        {
            case "snapshot":
                {
                    ResponsesEmulatorSnapshot snapshot = state.Snapshot();
                    return new JsonObject
                    {
                        ["responses"] = snapshot.Responses,
                        ["conversations"] = snapshot.Conversations,
                        ["conversationHeads"] = snapshot.ConversationHeads,
                        ["inputItems"] = snapshot.InputItems,
                        ["deletions"] = snapshot.Deletions,
                    };
                }
            case "response":
                return state.GetResponse(parts[1])?.DeepClone();
            case "inputItems":
                return state.GetInputItems(parts[1])?.DeepClone();
            case "conversation":
                return state.GetConversation(parts[1])?.DeepClone();
            case "head":
                return state.GetConversationHead(parts[1]) is { } topHead ? JsonValue.Create(topHead) : null;
            case "deletionFlag":
                {
                    ResponsesEmulatorDeletionKind flagKind = parts[1] == "response"
                        ? ResponsesEmulatorDeletionKind.Response
                        : ResponsesEmulatorDeletionKind.InputItems;
                    return state.GetDeletionFlag(flagKind, parts[2]) is { } flag
                        ? new JsonObject
                        {
                            ["deleted"] = flag.Deleted,
                            ["deletedAt"] = flag.DeletedAt,
                            ["expiresAt"] = flag.ExpiresAt,
                        }
                        : null;
                }
            case "stepResponse":
                {
                    JsonObject decorated = decoratedByIndex[int.Parse(parts[1])];
                    return state.GetResponse(decorated["id"]!.GetValue<string>())?.DeepClone();
                }
            case "stepInputItems":
                {
                    JsonObject decorated = decoratedByIndex[int.Parse(parts[1])];
                    return state.GetInputItems(decorated["id"]!.GetValue<string>())?.DeepClone();
                }
            case "stepConversation":
                {
                    JsonObject decorated = decoratedByIndex[int.Parse(parts[1])];
                    string conversationId = decorated["conversation"]!["id"]!.GetValue<string>();
                    return state.GetConversation(conversationId)?.DeepClone();
                }
            case "stepHead":
                {
                    JsonObject decorated = decoratedByIndex[int.Parse(parts[1])];
                    string conversationId = decorated["conversation"]!["id"]!.GetValue<string>();
                    return state.GetConversationHead(conversationId) is { } head ? JsonValue.Create(head) : null;
                }
            default:
                throw new InvalidOperationException($"Unknown query {query}");
        }
    }
}
