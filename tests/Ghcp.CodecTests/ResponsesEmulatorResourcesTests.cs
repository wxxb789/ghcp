using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorResourcesTests
{
    public static IEnumerable<string> CaseNames()
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ResponsesEmulatorFixture.FixturePath("resource-cases.json")));
        foreach (JsonElement row in document.RootElement.EnumerateArray())
        {
            yield return row.GetProperty("name").GetString()!;
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task CaseMatchesReference(string caseName, CancellationToken ct)
    {
        using JsonDocument cases = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("resource-cases.json"), ct);
        using JsonDocument oracleDoc = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("resource.oracle.json"), ct);
        JsonElement testCase = cases.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);
        JsonElement expected = oracleDoc.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);

        int ttl = testCase.TryGetProperty("ttlSeconds", out JsonElement ttlElement) ? ttlElement.GetInt32() : 14400;
        var clock = new FakeTimeProvider(ResponsesEmulatorFixture.Start);
        ResponsesEmulatorState state = ResponsesEmulatorFixture.CreateState(clock, ttl);
        ResponsesEmulatorFixture.Seed(state, testCase.TryGetProperty("seed", out JsonElement seed) ? seed : null);

        var actualOps = new JsonArray();
        foreach (JsonElement op in testCase.GetProperty("ops").EnumerateArray())
        {
            string operation = op.GetProperty("op").GetString()!;
            JsonObject actual;
            switch (operation)
            {
                case "advance":
                    {
                        int ms = op.GetProperty("ms").GetInt32();
                        clock.Advance(TimeSpan.FromMilliseconds(ms));
                        actual = new JsonObject
                        {
                            ["op"] = "advance",
                            ["ms"] = ms,
                            ["nowMs"] = clock.GetUtcNow().ToUnixTimeMilliseconds(),
                        };
                        break;
                    }
                case "query":
                    {
                        string query = op.GetProperty("query").GetString()!;
                        actual = new JsonObject
                        {
                            ["op"] = "query",
                            ["query"] = query,
                            ["value"] = EvaluateQuery(state, query),
                        };
                        break;
                    }
                case "retrieve":
                    actual = Execute(operation, () =>
                        ResponsesEmulatorResources.Retrieve(state, op.GetProperty("id").GetString()!));
                    break;
                case "list":
                    {
                        string id = op.GetProperty("id").GetString()!;
                        string? after = null;
                        int? limit = null;
                        string? order = null;
                        if (op.TryGetProperty("params", out JsonElement parameters))
                        {
                            if (parameters.TryGetProperty("after", out JsonElement afterElement))
                            {
                                after = afterElement.GetString();
                            }

                            if (parameters.TryGetProperty("limit", out JsonElement limitElement))
                            {
                                limit = limitElement.GetInt32();
                            }

                            if (parameters.TryGetProperty("order", out JsonElement orderElement))
                            {
                                order = orderElement.GetString();
                            }
                        }

                        actual = Execute(operation, () =>
                            ResponsesEmulatorResources.ListInputItems(state, id, after, limit, order));
                        break;
                    }
                case "delete":
                    actual = Execute(operation, () =>
                        ResponsesEmulatorResources.Delete(state, op.GetProperty("id").GetString()!));
                    break;
                default:
                    throw new InvalidOperationException($"Unknown op {operation}");
            }

            ResponsesEmulatorJson.Add(actualOps, actual);
        }

        var rowActual = new JsonObject
        {
            ["name"] = caseName,
            ["ops"] = actualOps,
        };
        await Assert.That(ResponsesEmulatorFixture.Canonical(rowActual))
            .IsEqualTo(ResponsesEmulatorFixture.Canonical(JsonNode.Parse(expected.GetRawText())))
            .Because(caseName);
    }

    private static JsonObject Execute(string operation, Func<byte[]> action)
    {
        try
        {
            byte[] bytes = action();
            return new JsonObject
            {
                ["op"] = operation,
                ["ok"] = true,
                ["value"] = JsonNode.Parse(bytes),
            };
        }
        catch (ProxyErrorException exception)
        {
            return new JsonObject
            {
                ["op"] = operation,
                ["ok"] = false,
                ["status"] = exception.Error.HttpStatus,
                ["error"] = ResponsesEmulatorFixture.ErrorBody(exception),
            };
        }
    }

    private static JsonNode? EvaluateQuery(ResponsesEmulatorState state, string query)
    {
        string[] parts = query.Split(':');
        switch (parts[0])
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
                return state.GetConversationHead(parts[1]) is { } head ? JsonValue.Create(head) : null;
            case "deletionFlag":
                {
                    ResponsesEmulatorDeletionKind kind = parts[1] == "response"
                        ? ResponsesEmulatorDeletionKind.Response
                        : ResponsesEmulatorDeletionKind.InputItems;
                    return state.GetDeletionFlag(kind, parts[2]) is { } flag
                        ? new JsonObject
                        {
                            ["deleted"] = flag.Deleted,
                            ["deletedAt"] = flag.DeletedAt,
                            ["expiresAt"] = flag.ExpiresAt,
                        }
                        : null;
                }
            default:
                throw new InvalidOperationException($"Unknown query {query}");
        }
    }
}
