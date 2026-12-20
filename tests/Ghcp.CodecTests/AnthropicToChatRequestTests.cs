using System.IO.Pipelines;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class AnthropicToChatRequestTests
{
    private static readonly HashSet<string> AllowedDeltas =
    [
        "chat-token-field", "legacy-upgrade", "lossy-counted", "messages-chat-no-choices",
        "messages-responses-pending", "messages-family-native", "messages-duplicate-keys", "messages-invalid-utf8",
        "messages-content-type", "diagnostic-headers", "queue-pending", "runtime-error-message", "tokenizer",
    ];

    internal static string DirectoryPath => FixtureJson.FixtureDirectory("AnthropicToChat");

    public static IEnumerable<string> CaseNames() =>
        Directory.EnumerateFiles(DirectoryPath, "*.in.json")
            .Select(static path => Path.GetFileName(path)[..^".in.json".Length])
            .Order(StringComparer.Ordinal);

    [Test, MethodDataSource(nameof(CaseNames)), Timeout(10_000)]
    public async Task RequestFixtureMatchesOracle(string name, CancellationToken ct)
    {
        using JsonDocument metadata = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".meta.json"));
        JsonElement meta = metadata.RootElement;
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".oracle.json"));
        JsonElement deltas = meta.GetProperty("deltas");
        foreach (JsonElement delta in deltas.EnumerateArray())
        {
            string id = delta.GetProperty("id").GetString()!;
            await Assert.That(AllowedDeltas.Contains(id)).IsTrue().Because($"{name}: {id}");
        }

        JsonElement expected = FixtureJson.ApplyDeltaPatches(oracle.RootElement, deltas);
        (CopilotChatEncodedRequest? encoded, ProxyError? error) = await ReplayAsync(name, meta, ct);
        int status = error?.HttpStatus ?? 200;
        await Assert.That(status).IsEqualTo(meta.GetProperty("expectedStatus").GetInt32()).Because(name);
        await Assert.That(encoded is null ? 0 : 1).IsEqualTo(meta.GetProperty("upstreamCalls").GetInt32()).Because(name);

        if (error is not null)
        {
            using JsonDocument actual = JsonDocument.Parse(AnthropicErrorEncoder.Encode(error));
            await Assert.That(FixtureJson.CanonicalEqual(actual.RootElement, expected)).IsTrue()
                .Because($"{name}: actual {actual.RootElement.GetRawText()}; expected {expected.GetRawText()}");
            return;
        }

        using JsonDocument fixture = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".out.chat.json"));
        await Assert.That(FixtureJson.CanonicalEqual(fixture.RootElement, expected)).IsTrue()
            .Because($"{name}: expected file must be the oracle plus its declared deltas");
        using JsonDocument result = JsonDocument.Parse(encoded!.Body, new JsonDocumentOptions { MaxDepth = 1024 });
        await Assert.That(FixtureJson.CanonicalEqual(result.RootElement, fixture.RootElement)).IsTrue()
            .Because($"{name}: actual {result.RootElement.GetRawText()}; expected {fixture.RootElement.GetRawText()}");

        var counts = encoded.Effects.CountBy(static effect => effect)
            .ToDictionary(static entry => entry.Key, static entry => entry.Value, StringComparer.Ordinal);
        JsonProperty[] expectedEffects = meta.GetProperty("effects").EnumerateObject().ToArray();
        await Assert.That(counts.Count).IsEqualTo(expectedEffects.Length).Because($"{name}: {string.Join(", ", counts.Keys)}");
        foreach (JsonProperty property in expectedEffects)
        {
            await Assert.That(counts.GetValueOrDefault(property.Name)).IsEqualTo(property.Value.GetInt32())
                .Because($"{name}: {property.Name}");
        }

        var headers = new Dictionary<string, string>(encoded.Headers, StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in meta.GetProperty("upstreamHeaders").EnumerateObject())
        {
            // These are assigned by transport, not by the codec. The HostTests pin those headers.
            if (property.Name is "editor-version" or "x-github-api-version")
            {
                continue;
            }

            bool present = headers.Remove(property.Name, out string? value);
            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                await Assert.That(present).IsFalse().Because($"{name}: unexpected {property.Name}");
                continue;
            }

            await Assert.That(present).IsTrue().Because($"{name}: {property.Name}");
            string expectedValue = property.Value.GetString()!;
            if (expectedValue == "<present>" && property.NameEquals("x-interaction-id"))
            {
                await Assert.That(Guid.TryParse(value, out _)).IsTrue().Because(name);
            }
            else
            {
                await Assert.That(value).IsEqualTo(expectedValue).Because($"{name}: {property.Name}");
            }
        }

        await Assert.That(headers.Count).IsEqualTo(0).Because($"{name}: unexpected headers {string.Join(", ", headers.Keys)}");
    }

    [Test, Timeout(10_000)]
    public async Task DecoderRetainsToolValuesAtTheDocumentDepthLimit(CancellationToken ct)
    {
        const int requestDepthLimit = 1024;
        // A tool schema is four containers from the root, while tool input is six.
        const int schemaDepth = requestDepthLimit - 4;
        const int argumentDepth = requestDepthLimit - 6;
        string schema = new string('[', schemaDepth) + "\"schema-leaf\"" + new string(']', schemaDepth);
        string arguments = new string('[', argumentDepth) + "\"argument-leaf\"" + new string(']', argumentDepth);
        string body = $$$"""
            {"model":"claude-sonnet-5","max_tokens":32,"tools":[{"name":"lookup","input_schema":{"type":"object","fixture":{{{schema}}}}}],"messages":[{"role":"assistant","content":[{"type":"tool_use","id":"call","name":"lookup","input":{"fixture":{{{arguments}}}}}]}]}
            """;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body), writable: false);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            AnthropicMessagesRequestFacts facts = AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json").Facts
                ?? throw new InvalidDataException("A Messages request at the documented depth limit must validate.");
            ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, new CopilotRequestContext());
            CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(request);
            using JsonDocument result = JsonDocument.Parse(encoded.Body, new JsonDocumentOptions { MaxDepth = requestDepthLimit + 1 });
            JsonElement parameters = result.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("parameters");
            await Assert.That(parameters.GetProperty("fixture").GetRawText()).IsEqualTo(schema);
            string? toolArguments = result.RootElement.GetProperty("messages")[0].GetProperty("tool_calls")[0]
                .GetProperty("function").GetProperty("arguments").GetString();
            await Assert.That(toolArguments).IsEqualTo("{\"fixture\":" + arguments + "}");
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    [Test, Timeout(10_000)]
    public async Task RequestEncoderRejectsEveryOutputFormat(CancellationToken ct)
    {
        var cases = new (string Name, ConversationOutputFormat Format)[]
        {
            (nameof(ConversationOutputFormat.TextFormat), new ConversationOutputFormat.TextFormat()),
            (nameof(ConversationOutputFormat.JsonObjectFormat), new ConversationOutputFormat.JsonObjectFormat()),
            (nameof(ConversationOutputFormat.JsonSchemaFormat),
                new ConversationOutputFormat.JsonSchemaFormat(ConversationJson.FromOwned("{}"u8.ToArray()))),
        };
        await AnthropicToChatUnionFixture.AssertCoverageAsync(nameof(ConversationOutputFormat), cases.Select(item => item.Name));
        foreach ((string name, ConversationOutputFormat format) in cases)
        {
            await AssertEncoderRejectionAsync(new ConversationRequest("claude-sonnet-5", "claude-sonnet-5") { OutputFormat = format },
                name, "unsupported_output_config_format");
        }
    }

    [Test, Timeout(10_000)]
    public async Task RequestEncoderProjectsFunctionToolsButRejectsBuiltinTools(CancellationToken ct)
    {
        ConversationJson schema = ConversationJson.FromOwned("{\"type\":\"object\"}"u8.ToArray());
        var function = new ConversationToolDeclaration.FunctionTool(ConversationText.FromOwned("lookup"), null, schema);
        var builtin = new ConversationToolDeclaration.BuiltinTool(ConversationText.FromOwned("web_search_20250305"),
            ConversationJson.FromOwned("{\"type\":\"web_search_20250305\"}"u8.ToArray()), ClientProtocol.AnthropicMessages);
        await AnthropicToChatUnionFixture.AssertCoverageAsync(nameof(ConversationToolDeclaration),
            [nameof(ConversationToolDeclaration.FunctionTool), nameof(ConversationToolDeclaration.BuiltinTool)]);
        var request = new ConversationRequest("claude-sonnet-5", "claude-sonnet-5");
        CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(request with { Tools = [function] });
        using JsonDocument result = JsonDocument.Parse(encoded.Body);
        JsonElement tool = result.RootElement.GetProperty("tools")[0];
        await Assert.That(tool.GetProperty("type").GetString()).IsEqualTo("function");
        await Assert.That(tool.GetProperty("function").GetProperty("name").GetString()).IsEqualTo("lookup");
        await AssertEncoderRejectionAsync(request with { Tools = [builtin] }, nameof(ConversationToolDeclaration.BuiltinTool),
            "unsupported_server_tool");
    }

    [Test, Timeout(10_000)]
    public async Task RequestOracleIncludesAllRequiredDepthsAndAtLeast45Cases(CancellationToken ct)
    {
        string[] names = CaseNames().ToArray();
        await Assert.That(names.Length).IsGreaterThanOrEqualTo(45);
        // J.1 crosses object and array boundaries, including both alternating root shapes.
        var requiredShapes = new HashSet<string>(StringComparer.Ordinal);
        foreach (int depth in new[] { 15, 16, 17, 31, 32, 33, 63, 64, 65 })
        {
            requiredShapes.Add(new string('O', depth));
            requiredShapes.Add(new string('A', depth));
            requiredShapes.Add(string.Create(depth, 'O', static (shape, first) => AlternatingShape(shape, first)));
            requiredShapes.Add(string.Create(depth, 'A', static (shape, first) => AlternatingShape(shape, first)));
        }
        foreach (string name in names)
        {
            if (!name.StartsWith("depth-", StringComparison.Ordinal))
            {
                continue;
            }

            using JsonDocument input = JsonDocument.Parse(
                File.ReadAllBytes(Path.Combine(DirectoryPath, name + ".in.json")),
                new JsonDocumentOptions { MaxDepth = 1024 });
            JsonElement messages = input.RootElement.GetProperty("messages");
            JsonElement parameters = input.RootElement.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("fixture");
            JsonElement arguments = messages[0].GetProperty("content")[0].GetProperty("input").GetProperty("fixture");
            JsonElement result = messages[1].GetProperty("content")[0].GetProperty("content");
            string shape = NestingShape(parameters);
            await Assert.That(NestingShape(arguments)).IsEqualTo(shape).Because(name);
            await Assert.That(NestingShape(result)).IsEqualTo(shape).Because(name);
            await Assert.That(requiredShapes.Remove(shape)).IsTrue().Because($"Unexpected or duplicate nesting shape: {name}");
        }

        await Assert.That(requiredShapes.Count).IsEqualTo(0).Because($"missing schema nesting: {string.Join(", ", requiredShapes)}");
    }

    internal static async Task<(CopilotChatEncodedRequest? Encoded, ProxyError? Error)> ReplayAsync(
        string name,
        JsonElement meta,
        CancellationToken ct)
    {
        byte[] body = await File.ReadAllBytesAsync(Path.Combine(DirectoryPath, name + ".in.json"), ct);
        using var stream = new MemoryStream(body);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            var headers = new HeaderDictionary();
            foreach (JsonProperty header in meta.GetProperty("requestHeaders").EnumerateObject())
            {
                headers[header.Name] = header.Value.GetString();
            }

            AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
                lease.Memory,
                headers.TryGetValue("content-type", out var contentType) ? contentType.ToString() : "application/json",
                acceptToolReference: meta.TryGetProperty("acceptToolReference", out JsonElement optIn) && optIn.GetBoolean());
            if (validation.Error is { } validationError)
            {
                return (null, validationError);
            }

            AnthropicMessagesRequestFacts facts = validation.Facts!;
            var selection = WireSelector.Select(ClientProtocol.AnthropicMessages, facts.GenericFacts, new ModelProfile(null));
            if (selection.Rejection is { } formatError)
            {
                return (null, formatError);
            }

            await Assert.That(selection.Decision.Wire).IsEqualTo(UpstreamWire.CopilotChat).Because(name);
            ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(lease, facts, facts.Model, CopilotRequestContext.Read(headers));
            try
            {
                return (CopilotChatRequestEncoder.Encode(request), null);
            }
            catch (ProxyErrorException exception)
            {
                return (null, exception.Error);
            }
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    private static async Task AssertEncoderRejectionAsync(ConversationRequest request, string name, string expectedCode)
    {
        try
        {
            CopilotChatRequestEncoder.Encode(request);
        }
        catch (ProxyErrorException exception)
        {
            await Assert.That(exception.Error.HttpStatus).IsEqualTo(400).Because(name);
            await Assert.That(exception.Error.Code).IsEqualTo(expectedCode).Because(name);
            return;
        }

        throw new InvalidDataException($"Chat encoded the unsupported {name} case.");
    }

    private static void AlternatingShape(Span<char> shape, char first)
    {
        for (int index = 0; index < shape.Length; index++)
        {
            shape[index] = (index & 1) == 0 ? first : first == 'O' ? 'A' : 'O';
        }
    }

    private static string NestingShape(JsonElement element)
    {
        var shape = new System.Text.StringBuilder();
        while (element.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                shape.Append('O');
                element = element.EnumerateObject().Single().Value;
            }
            else
            {
                shape.Append('A');
                element = element.EnumerateArray().Single();
            }
        }

        return shape.ToString();
    }
}
