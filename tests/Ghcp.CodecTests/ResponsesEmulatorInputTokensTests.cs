using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorInputTokensTests
{
    public static IEnumerable<string> CaseNames()
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ResponsesEmulatorFixture.FixturePath("input-tokens-cases.json")));
        foreach (JsonElement row in document.RootElement.EnumerateArray())
        {
            yield return row.GetProperty("name").GetString()!;
        }
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task CaseMatchesReference(string caseName, CancellationToken ct)
    {
        using JsonDocument cases = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("input-tokens-cases.json"), ct);
        using JsonDocument oracleDoc = await ResponsesEmulatorFixture.ReadJsonAsync(
            ResponsesEmulatorFixture.FixturePath("input-tokens.oracle.json"), ct);
        JsonElement testCase = cases.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);
        JsonElement expected = oracleDoc.RootElement.EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == caseName);
        ModelCatalog catalog = await ResponsesEmulatorFixture.CreateCatalogAsync(ct);

        JsonObject actual;
        if (testCase.TryGetProperty("subcases", out JsonElement subcases))
        {
            var actualSubcases = new JsonArray();
            var expectedSubcases = expected.GetProperty("subcases").EnumerateArray().ToDictionary(
                item => item.GetProperty("name").GetString()!,
                item => item,
                StringComparer.Ordinal);
            foreach (JsonElement subcase in subcases.EnumerateArray())
            {
                string name = subcase.GetProperty("name").GetString()!;
                JsonObject result = await EvaluateAsync(
                    catalog,
                    subcase.GetProperty("payload"),
                    subcase.TryGetProperty("seed", out JsonElement seed) ? seed : testCase.TryGetProperty("seed", out JsonElement topSeed) ? topSeed : null,
                    ct);
                result["name"] = name;
                ResponsesEmulatorJson.Add(actualSubcases, result);
                await AssertTokenizerFallbackAsync(caseName, expectedSubcases[name], result);
            }

            actual = new JsonObject
            {
                ["name"] = caseName,
                ["subcases"] = actualSubcases,
            };
        }
        else
        {
            actual = await EvaluateAsync(
                catalog,
                testCase.GetProperty("payload"),
                testCase.TryGetProperty("seed", out JsonElement seed) ? seed : null,
                ct);
            actual["name"] = caseName;
            await AssertTokenizerFallbackAsync(caseName, expected, actual);
            if (caseName == "continuation-previous-response-id")
            {
                JsonObject payload = ResponsesEmulatorFixture.ParseObject(testCase.GetProperty("payload"));
                payload.Remove("previous_response_id");
                using JsonDocument payloadDocument = JsonDocument.Parse(payload.ToJsonString());
                JsonObject currentOnly = await EvaluateAsync(catalog, payloadDocument.RootElement, null, ct);
                int fullTokens = actual["value"]!["input_tokens"]!.GetValue<int>();
                int currentTokens = currentOnly["value"]!["input_tokens"]!.GetValue<int>();
                await Assert.That(fullTokens).IsGreaterThan(currentTokens);
            }
        }

        JsonObject trimmedExpected = (JsonObject)JsonNode.Parse(expected.GetRawText())!;
        RemoveDerivedFields(trimmedExpected);
        await Assert.That(ResponsesEmulatorFixture.Canonical(actual))
            .IsEqualTo(ResponsesEmulatorFixture.Canonical(trimmedExpected))
            .Because(caseName);
    }

    private static async Task AssertTokenizerFallbackAsync(string caseName, JsonElement expected, JsonObject actual)
    {
        await Task.CompletedTask;
        if (!expected.TryGetProperty("o200kInputTokens", out JsonElement o200kElement)
            || actual["kind"]?.GetValue<string>() != "value")
        {
            return;
        }

        int o200k = o200kElement.GetInt32();
        int actualTokens = actual["value"]!["input_tokens"]!.GetValue<int>();
        if (caseName == "cl100k-tokenizer-selected")
        {
            await Assert.That(actualTokens).IsNotEqualTo(o200k);
        }
        else if (caseName is "absent-or-unknown-tokenizer-defaults-o200k" or "legacy-tokenizer-falls-back-o200k")
        {
            await Assert.That(actualTokens).IsEqualTo(o200k);
        }
    }

    private static void RemoveDerivedFields(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            obj.Remove("o200kInputTokens");
            foreach (KeyValuePair<string, JsonNode?> property in obj.ToList())
            {
                RemoveDerivedFields(property.Value);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                RemoveDerivedFields(item);
            }
        }
    }

    private static async Task<JsonObject> EvaluateAsync(
        ModelCatalog catalog,
        JsonElement payload,
        JsonElement? seed,
        CancellationToken ct)
    {
        var clock = new FakeTimeProvider(ResponsesEmulatorFixture.Start);
        ResponsesEmulatorState state = ResponsesEmulatorFixture.CreateState(clock);
        ResponsesEmulatorFixture.Seed(state, seed);
        byte[] bytes = Encoding.UTF8.GetBytes(payload.GetRawText());
        OpenAiResponsesValidationResult validation = new OpenAiResponsesAdapter()
            .Validate(bytes, "application/json", useFunctionApplyPatch: true, inputTokensMode: true);
        if (validation.Error is not null)
        {
            var validationError = new JsonObject
            {
                ["kind"] = "error",
                ["status"] = validation.Error.HttpStatus,
                ["error"] = new JsonObject
                {
                    ["message"] = validation.Error.Message,
                    ["type"] = "invalid_request_error",
                    ["param"] = validation.Error.Param,
                },
            };
            await Task.CompletedTask;
            return validationError;
        }

        try
        {
            byte[] result = ResponsesEmulatorResources.InputTokens(state, validation.Facts!, catalog);
            return new JsonObject
            {
                ["kind"] = "value",
                ["value"] = JsonNode.Parse(result),
            };
        }
        catch (ProxyErrorException exception)
        {
            await Task.CompletedTask;
            return new JsonObject
            {
                ["kind"] = "error",
                ["status"] = exception.Error.HttpStatus,
                ["error"] = ResponsesEmulatorFixture.ErrorBody(exception),
            };
        }
    }
}
