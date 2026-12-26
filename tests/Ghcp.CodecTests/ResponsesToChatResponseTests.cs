using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class ResponsesToChatResponseTests
{
    public static IEnumerable<string> CaseNames() =>
        ResponsesChatBridgeFixture.Names("response", "*.upstream.json");

    internal static string Normalize(string text)
    {
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        string trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            JsonNode node = JsonNode.Parse(text)!;
            NormalizeNode(node, counters);
            return node.ToJsonString();
        }

        var lines = new List<string>();
        foreach (string line in text.Split('\n'))
        {
            const string prefix = "data: ";
            if (line.StartsWith(prefix, StringComparison.Ordinal) && line.Length > prefix.Length)
            {
                try
                {
                    if (JsonNode.Parse(line[prefix.Length..]) is { } node)
                    {
                        NormalizeNode(node, counters);
                        lines.Add(prefix + node.ToJsonString());
                        continue;
                    }
                }
                catch (JsonException)
                {
                }
            }

            lines.Add(line);
        }

        return string.Join('\n', lines);
    }

    private static void NormalizeNode(JsonNode node, Dictionary<string, int> counters)
    {
        if (node is JsonObject obj)
        {
            foreach (string name in obj.Select(static property => property.Key).ToList())
            {
                JsonNode? value = obj[name];
                if (name == "created_at" && value is JsonValue created && created.TryGetValue<long>(out _))
                {
                    obj[name] = 1700000000;
                    continue;
                }

                if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text)
                    && GeneratedIdPrefix(text) is { } prefix)
                {
                    counters.TryGetValue(prefix, out int next);
                    next++;
                    counters[prefix] = next;
                    obj[name] = $"{prefix}_fixture_{next}";
                    continue;
                }

                if (value is not null)
                {
                    NormalizeNode(value, counters);
                }
            }

            return;
        }

        if (node is JsonArray array)
        {
            for (int index = 0; index < array.Count; index++)
            {
                JsonNode? value = array[index];
                if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text)
                    && GeneratedIdPrefix(text) is { } prefix)
                {
                    counters.TryGetValue(prefix, out int next);
                    next++;
                    counters[prefix] = next;
                    array[index] = $"{prefix}_fixture_{next}";
                }
                else if (value is not null)
                {
                    NormalizeNode(value, counters);
                }
            }
        }
    }

    private static string? GeneratedIdPrefix(string text)
    {
        int underscore = text.IndexOf('_');
        if (underscore <= 0 || text.Length - underscore - 1 != 24)
        {
            return null;
        }

        string prefix = text[..underscore];
        if (prefix is not ("resp" or "msg" or "fc" or "ctc"))
        {
            return null;
        }

        foreach (char value in text[(underscore + 1)..])
        {
            if (!char.IsAsciiHexDigitLower(value))
            {
                return null;
            }
        }

        return prefix;
    }

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task ResponseCaseMatchesTheReference(string caseName, CancellationToken ct)
    {
        string expectedPath = ResponsesChatBridgeFixture.DirectoryPath("response", caseName + ".client.json");
        using JsonDocument meta = FixtureJson.ReadDocument(
            ResponsesChatBridgeFixture.DirectoryPath("response", caseName + ".meta.json"));
        JsonElement root = meta.RootElement;
        JsonElement requestElement = root.GetProperty("request");
        byte[] requestBody = Encoding.UTF8.GetBytes(requestElement.GetRawText());
        OpenAiResponsesValidationResult validation = ResponsesChatBridgeFixture.Validate(requestBody, true);
        await Assert.That(validation.Error).IsNull().Because($"{caseName}: request validation");
        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = await ResponsesChatBridgeFixture.ResolveAsync(
            root,
            facts.Model,
            ModelResolutionScope.Responses,
            ct);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        using RequestBufferLease lease = await ResponsesChatBridgeFixture.LeaseAsync(requestBody, ct);
        ResponsesChatBridgeEncoded encoded = ResponsesChatBridgeRequest.Encode(
            lease,
            facts,
            profile,
            resolution,
            new Ghcp.Features.CopilotRequestHeaders.CopilotRequestContext(),
            useFunctionApplyPatch: true);

        string upstreamPath =
            ResponsesChatBridgeFixture.DirectoryPath("response", caseName + ".upstream.json");
        byte[] upstream = File.ReadAllBytes(upstreamPath);
        using (JsonDocument upstreamDocument = FixtureJson.ReadDocument(upstreamPath))
        {
            if (upstreamDocument.RootElement.ValueKind == JsonValueKind.Object
                && upstreamDocument.RootElement.TryGetProperty("raw", out JsonElement raw))
            {
                upstream = Encoding.UTF8.GetBytes(raw.GetString()!);
            }
        }

        int expectedStatus = root.GetProperty("expectedStatus").GetInt32();
        var effects = new List<string>();
        byte[]? actual = null;
        ProxyErrorException? rejection = null;
        try
        {
            ConversationResponse response = CopilotChatBridgeDecoder.Decode(
                upstream,
                effects.Add,
                encoded.Context.OutputCharLimit,
                encoded.Context.RequestModel);
            actual = OpenAiResponsesResponseEncoder.Encode(response, encoded.Context);
        }
        catch (ProxyErrorException exception)
        {
            rejection = exception;
        }

        string expected = Normalize(await File.ReadAllTextAsync(expectedPath, ct));
        if (rejection is not null)
        {
            await Assert.That(rejection.Error.HttpStatus).IsEqualTo(expectedStatus).Because(caseName);
            string error = Normalize(Encoding.UTF8.GetString(OpenAiErrorEncoder.Encode(rejection.Error)));
            await Assert.That(FixtureJson.CanonicalEqual(JsonElement.Parse(error), JsonElement.Parse(expected)))
                .IsTrue()
                .Because($"{caseName}: actual {error} expected {expected}");
        }
        else
        {
            await Assert.That(expectedStatus).IsEqualTo(200).Because(caseName);
            string text = Normalize(Encoding.UTF8.GetString(actual!));
            await Assert.That(FixtureJson.CanonicalEqual(JsonElement.Parse(text), JsonElement.Parse(expected)))
                .IsTrue()
                .Because($"{caseName}: actual {text} expected {expected}");
        }

        string effectsPath = ResponsesChatBridgeFixture.DirectoryPath("response", caseName + ".effects.json");
        var expectedEffects = new List<string>();
        if (File.Exists(effectsPath))
        {
            using JsonDocument effectsDocument = FixtureJson.ReadDocument(effectsPath);
            expectedEffects = effectsDocument.RootElement.EnumerateArray()
                .Select(static item => item.GetString()!).ToList();
        }

        await Assert.That(string.Join("\n", effects.Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join("\n", expectedEffects.Order(StringComparer.Ordinal)))
            .Because($"{caseName}: effects");
    }
}
