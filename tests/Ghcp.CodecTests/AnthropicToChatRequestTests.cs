using System.IO.Pipelines;
using System.Text;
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
    internal static string DirectoryPath => FixtureJson.FixtureDirectory("AnthropicToChat");

    public static IEnumerable<string> CaseNames() =>
        Directory.EnumerateFiles(DirectoryPath, "*.in.json")
            .Select(static path => Path.GetFileName(path)[..^".in.json".Length])
            .Order(StringComparer.Ordinal);

    public static IEnumerable<string> TranslationCases() => CaseNames().Except(ChatRequestShapingTests.MessagesCases());

    [Test, MethodDataSource(nameof(TranslationCases)), Timeout(10_000)]
    public Task RequestFixtureMatchesOracle(string name, CancellationToken ct) => AssertRequestFixtureAsync(name, ct);

    internal static async Task AssertRequestFixtureAsync(string name, CancellationToken ct)
    {
        using JsonDocument metadata = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".meta.json"));
        JsonElement meta = metadata.RootElement;
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".oracle.json"));
        JsonElement deltas = meta.GetProperty("deltas");
        foreach (JsonElement delta in deltas.EnumerateArray())
        {
            FixtureJson.RequireTranslationDeltaId(name, delta);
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
    public async Task TypedToolResultRetainsTextAndImageOrderAtTheRequestDepthLimit(CancellationToken ct)
    {
        const int requestDepthLimit = 1024;
        // The text block is seven containers from the root; the image source adds another.
        string cacheHint = NestedArrays(requestDepthLimit - 7);
        string imageExtension = NestedArrays(requestDepthLimit - 8);
        string body = $$$"""
            {"model":"claude-sonnet-5","max_tokens":16,"messages":[{"role":"user","content":[{
                "content":[
                    {"type":"text","cache_control":{{{cacheHint}}},"text":"before"},
                    {"type":"image","source":{"type":"base64","media_type":"image/png","future_hint":{{{imageExtension}}},"data":"aGVsbG8="}},
                    {"type":"text","text":"after"}
                ],
                "type":"tool_result","tool_use_id":"call-1","is_error":false
            }]}]}
            """;
        var (encoded, error, _) = await EncodeInlineAsync(body, ct);

        await Assert.That(error).IsNull();
        using JsonDocument result = JsonDocument.Parse(encoded!.Body);
        JsonElement messages = result.RootElement.GetProperty("messages");
        await Assert.That(messages.GetArrayLength()).IsEqualTo(1);
        JsonElement message = messages[0];
        await Assert.That(message.GetProperty("role").GetString()).IsEqualTo("tool");
        await Assert.That(message.GetProperty("tool_call_id").GetString()).IsEqualTo("call-1");
        JsonElement content = message.GetProperty("content");
        await Assert.That(content.GetArrayLength()).IsEqualTo(3);
        await Assert.That(content[0].GetProperty("type").GetString()).IsEqualTo("text");
        await Assert.That(content[0].GetProperty("text").GetString()).IsEqualTo("before");
        await Assert.That(content[1].GetProperty("type").GetString()).IsEqualTo("image_url");
        await Assert.That(content[1].GetProperty("image_url").GetProperty("url").GetString())
            .IsEqualTo("data:image/png;base64,aGVsbG8=");
        await Assert.That(content[2].GetProperty("type").GetString()).IsEqualTo("text");
        await Assert.That(content[2].GetProperty("text").GetString()).IsEqualTo("after");
        await Assert.That(encoded.Headers["copilot-vision-request"]).IsEqualTo("true");
        await Assert.That(encoded.Effects.Count).IsEqualTo(3);
        await Assert.That(encoded.Effects.Contains("lossy_field_ignored:messages[*].content[*].content[*].cache_control")).IsTrue();
        await Assert.That(encoded.Effects.Contains("lossy_field_ignored:messages[*].content[*].content[*].source.future_hint")).IsTrue();
        await Assert.That(encoded.Effects.Contains("lossy_tool_result_error_flag_dropped")).IsTrue();

        static string NestedArrays(int count) => new string('[', count) + "0" + new string(']', count);
    }

    [Test, Timeout(10_000)]
    public async Task FunctionSchemaIsForwardedWithRawNumberLiterals(CancellationToken ct)
    {
        const string body = """
            {"model":"claude-sonnet-5","max_tokens":16,"messages":[{"role":"user","content":"hi"}],"tools":[{"name":"lookup","input_schema":{"type":"object","maximum":9007199254740993,"properties":{"n":{"multipleOf":1e2}}}}]}
            """;
        var (encoded, error, _) = await EncodeInlineAsync(body, ct);

        await Assert.That(error).IsNull();
        string actual = Encoding.UTF8.GetString(encoded!.Body.Span);
        await Assert.That(actual.Contains("\"maximum\":9007199254740993", StringComparison.Ordinal)).IsTrue();
        await Assert.That(actual.Contains("\"multipleOf\":1e2", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task NestedSchemaPrecisionMatchesPinnedOracle(CancellationToken ct)
    {
        const string name = "tool-schema-precision";
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".oracle.json"));
        JsonElement oracleMaximum = oracle.RootElement.GetProperty("tools")[0].GetProperty("function")
            .GetProperty("parameters").GetProperty("properties").GetProperty("limit").GetProperty("maximum");
        await Assert.That(oracleMaximum.GetRawText()).IsEqualTo("9007199254740992");

        string body = await File.ReadAllTextAsync(Path.Combine(DirectoryPath, name + ".in.json"), ct);
        var (encoded, error, _) = await EncodeInlineAsync(body, ct);
        await Assert.That(error).IsNull();
        string actual = Encoding.UTF8.GetString(encoded!.Body.Span);
        await Assert.That(actual.Contains("\"maximum\":9007199254740993", StringComparison.Ordinal)).IsTrue();
        await Assert.That(actual.Contains("\"multipleOf\":1e2", StringComparison.Ordinal)).IsTrue();

        using JsonDocument expected = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".out.chat.json"));
        JsonElement expectedMaximum = expected.RootElement.GetProperty("tools")[0].GetProperty("function")
            .GetProperty("parameters").GetProperty("properties").GetProperty("limit").GetProperty("maximum");
        await Assert.That(expectedMaximum.GetRawText()).IsEqualTo("9007199254740993");
    }

    [Test, Timeout(10_000)]
    public async Task DocumentSourceEmptyStringsUseFallbacks(CancellationToken ct)
    {
        const string name = "document-empty-source";
        using JsonDocument oracle = FixtureJson.ReadDocument(Path.Combine(DirectoryPath, name + ".oracle.json"));
        string body = await File.ReadAllTextAsync(Path.Combine(DirectoryPath, name + ".in.json"), ct);
        var (encoded, error, _) = await EncodeInlineAsync(body, ct);

        await Assert.That(error).IsNull();
        using JsonDocument result = JsonDocument.Parse(encoded!.Body);
        JsonElement[] expected = oracle.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        JsonElement[] actual = result.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        await Assert.That(actual.Length).IsEqualTo(expected.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            await Assert.That(actual[index].GetProperty("content").GetString())
                .IsEqualTo(expected[index].GetProperty("content").GetString());
        }

        await Assert.That(actual[0].GetProperty("content").GetString()).IsEqualTo("[document attachment omitted: ]");
        await Assert.That(actual[1].GetProperty("content").GetString()).IsEqualTo("[document attachment omitted: unknown]");
        await Assert.That(actual[2].GetProperty("content").GetString()).IsEqualTo("[document: ]");
    }

    [Test, Timeout(10_000)]
    public async Task OutputFormatSchemaToleratesLoneSurrogatePropertyNames(CancellationToken ct)
    {
        const string body = """{"model":"claude-sonnet-5","max_tokens":32,"messages":[{"role":"user","content":"hello"}],"output_config":{"format":{"type":"json_schema","schema":{"type":"object","\ud800":1,"__proto__":{"poison":true},"a":2}}}}""";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body), writable: false);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            AnthropicMessagesRequestFacts facts = AnthropicMessagesRequestValidator.Validate(lease.Memory, "application/json").Facts
                ?? throw new InvalidDataException("A Messages request with an output format schema must validate.");
            ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
                lease,
                facts,
                facts.Model,
                new CopilotRequestContext());
            var format = (ConversationOutputFormat.JsonSchemaFormat)request.OutputFormat!;
            string schema = Encoding.UTF8.GetString(format.Schema.Span);
            await Assert.That(schema.Contains("\"\\ud800\":1", StringComparison.Ordinal)).IsTrue();
            await Assert.That(schema.Contains("__proto__", StringComparison.Ordinal)).IsFalse();
            await Assert.That(schema.Contains("\"a\":2", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    [Test, Timeout(10_000)]
    public async Task EmptyTextBlockRecordsCacheAndCitationLosses(CancellationToken ct)
    {
        const string body = """
            {"model":"claude-sonnet-5","max_tokens":16,"messages":[{"role":"user","content":[{"type":"text","text":"","cache_control":{"type":"ephemeral"},"citations":[]},{"type":"text","text":"kept"}]}]}
            """;
        var (encoded, error, _) = await EncodeInlineAsync(body, ct);

        await Assert.That(error).IsNull();
        using JsonDocument result = JsonDocument.Parse(encoded!.Body);
        await Assert.That(result.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()).IsEqualTo("kept");
        await Assert.That(encoded.Effects.Count(effect => effect == "lossy_field_ignored:messages[*].content[*].cache_control"))
            .IsEqualTo(1);
        await Assert.That(encoded.Effects.Count(effect => effect == "lossy_field_ignored:messages[*].content[*].citations"))
            .IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task EncoderCountsClientHintsFromTypedIrWithoutExtensions(CancellationToken ct)
    {
        ConversationText text = ConversationText.FromOwned("hello");
        ConversationJson hint = ConversationJson.FromOwned("{\"type\":\"ephemeral\"}"u8.ToArray());
        var request = new ConversationRequest("claude-sonnet-5", "claude-sonnet-5")
        {
            Instructions = [new ConversationPart.TextPart(text) { CacheHint = hint }],
            Turns =
            [
                new ConversationTurn(ConversationRole.User,
                [
                    new ConversationPart.TextPart(text) { CacheHint = hint, Citations = hint },
                    new ConversationPart.ToolResultPart(
                        ConversationText.FromOwned("call-1"),
                        [new ConversationPart.TextPart(text) { CacheHint = hint, Citations = hint }]),
                ]),
            ],
        };

        CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(request);

        string[] expected =
        [
            "lossy_field_ignored:system[*].cache_control",
            "lossy_field_ignored:messages[*].content[*].cache_control",
            "lossy_field_ignored:messages[*].content[*].citations",
            "lossy_field_ignored:messages[*].content[*].content[*].cache_control",
            "lossy_field_ignored:messages[*].content[*].content[*].citations",
        ];
        await Assert.That(encoded.Effects.Count).IsEqualTo(expected.Length);
        foreach (string effect in expected)
        {
            await Assert.That(encoded.Effects.Count(actual => actual == effect)).IsEqualTo(1).Because(effect);
        }
    }

    [Test, Timeout(10_000)]
    public async Task DecoderKeepsModeledFieldsOutOfExtensions(CancellationToken ct)
    {
        const string body = """
            {"model":"claude-sonnet-5","max_tokens":16,"messages":[{"role":"user","content":[{"type":"text","text":"hello","cache_control":{"type":"ephemeral"},"citations":[]}]}],"tools":[{"name":"lookup","input_schema":{"type":"object"},"cache_control":{"type":"ephemeral"},"strict":true}],"tool_choice":{"type":"tool","name":"lookup","disable_parallel_tool_use":true}}
            """;
        var (encoded, error, request) = await EncodeInlineAsync(body, ct);

        await Assert.That(error).IsNull();
        var text = (ConversationPart.TextPart)request!.Turns[0].Parts[0];
        await Assert.That(text.CacheHint).IsNotNull();
        await Assert.That(text.Citations).IsNotNull();
        await Assert.That(((ConversationToolDeclaration.FunctionTool)request.Tools![0]).Strict).IsTrue();
        await Assert.That(request.ToolChoice!.ParallelToolCalls).IsFalse();
        await Assert.That(request.Extensions.Fields.All(field => field.Path == "tools[*].cache_control")).IsTrue();

        await Assert.That(encoded!.Effects.Contains("lossy_field_ignored:messages[*].content[*].cache_control")).IsTrue();
        await Assert.That(encoded.Effects.Contains("lossy_field_ignored:messages[*].content[*].citations")).IsTrue();
        await Assert.That(encoded.Effects.Contains("lossy_field_ignored:tools[*].cache_control")).IsTrue();
        await Assert.That(encoded.Effects.Contains("lossy_field_ignored:tools[*].strict")).IsTrue();
        await Assert.That(encoded.Effects.Contains("lossy_field_ignored:tool_choice.disable_parallel_tool_use")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task DocumentLossesAreCountedPerOccurrence(CancellationToken ct)
    {
        const string body = """
            {"model":"claude-sonnet-5","max_tokens":16,"messages":[
                {"role":"user","content":[{"type":"document","title":"Attachment","source":{"type":"text","data":"user document"}}]},
                {"role":"user","content":[{"type":"tool_result","tool_use_id":"call-1","content":[
                    {"type":"document","title":"","source":{"type":"content","future_hint":1,"content":[
                        {"type":"text","text":" one ","cache_control":{"type":"ephemeral"},"citations":[],"future_hint":1},
                        {"type":"text","text":"\ttwo\n","cache_control":null,"citations":null,"future_hint":2,"another_hint":{"nested":true}}
                    ]}},
                    {"type":"document","title":null,"source":{"type":"file","file_id":"file-1","future_hint":2}},
                    {"type":"document","source":{"type":"text","data":" three "}}
                ]}]}
            ]}
            """;
        var (encoded, error, _) = await EncodeInlineAsync(body, ct);

        await Assert.That(error).IsNull();
        using JsonDocument result = JsonDocument.Parse(encoded!.Body);
        JsonElement messages = result.RootElement.GetProperty("messages");
        await Assert.That(messages[0].GetProperty("content").GetString()).IsEqualTo("[document attachment omitted: text]");
        JsonElement content = messages[1].GetProperty("content");
        await Assert.That(content.GetArrayLength()).IsEqualTo(3);
        await Assert.That(content[0].GetProperty("text").GetString()).IsEqualTo("[document]\none\ntwo");
        await Assert.That(content[1].GetProperty("text").GetString()).IsEqualTo("[document: file-1]");
        await Assert.That(content[2].GetProperty("text").GetString()).IsEqualTo("[document]\nthree");

        const string blockEffect = "lossy_field_ignored:messages[*].content[*]";
        const string toolDocumentEffect = blockEffect + ".content[*]";
        const string sourceItemEffect = toolDocumentEffect + ".source.content[*]";
        (string Effect, int Count)[] expected =
        [
            ("lossy_document_flattened", 4),
            (blockEffect + ".title", 1),
            (toolDocumentEffect + ".title", 2),
            (toolDocumentEffect + ".source.future_hint", 2),
            (sourceItemEffect + ".cache_control", 2),
            (sourceItemEffect + ".citations", 2),
            (sourceItemEffect + ".future_hint", 2),
            (sourceItemEffect + ".another_hint", 1),
        ];
        await Assert.That(encoded.Effects.Count).IsEqualTo(expected.Sum(entry => entry.Count));
        foreach ((string effect, int count) in expected)
        {
            await Assert.That(encoded.Effects.Count(actual => actual == effect)).IsEqualTo(count).Because(effect);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ExplicitThinkingBudgetIsCountedOnlyWhenTheProfileDropsIt(CancellationToken ct)
    {
        const string nonClaudeBody = """
            {"model":"gpt-4.1","max_tokens":16,"thinking":{"type":"enabled","budget_tokens":24001},"output_config":{"effort":"low"},"messages":[{"role":"user","content":"hi"}]}
            """;
        var (nonClaude, nonClaudeError, _) = await EncodeInlineAsync(nonClaudeBody, ct);

        await Assert.That(nonClaudeError).IsNull();
        await Assert.That(nonClaude!.Effects.Count(effect => effect == "lossy_field_ignored:thinking.budget_tokens")).IsEqualTo(1);
        using (JsonDocument nonClaudeChat = JsonDocument.Parse(nonClaude.Body))
        {
            await Assert.That(nonClaudeChat.RootElement.TryGetProperty("thinking_budget", out _)).IsFalse();
            await Assert.That(nonClaudeChat.RootElement.GetProperty("reasoning_effort").GetString()).IsEqualTo("low");
        }

        const string claudeBody = """
            {"model":"claude-sonnet-5","max_tokens":16,"thinking":{"type":"enabled","budget_tokens":24001},"output_config":{"effort":"low"},"messages":[{"role":"user","content":"hi"}]}
            """;
        var (claude, claudeError, _) = await EncodeInlineAsync(claudeBody, ct);

        await Assert.That(claudeError).IsNull();
        await Assert.That(claude!.Effects.Contains("lossy_field_ignored:thinking.budget_tokens")).IsFalse();
        using JsonDocument claudeChat = JsonDocument.Parse(claude.Body);
        await Assert.That(claudeChat.RootElement.GetProperty("thinking_budget").GetDouble()).IsEqualTo(24001);
    }

    [Test, Timeout(10_000)]
    public async Task ReasoningAfterToolCallDoesNotCountAsInterleaving(CancellationToken ct)
    {
        const string body = """
            {"model":"claude-sonnet-5","max_tokens":16,"tools":[{"name":"lookup","input_schema":{"type":"object"}}],"messages":[{"role":"assistant","content":[{"type":"tool_use","id":"call-1","name":"lookup","input":{}},{"type":"thinking","thinking":"hidden","signature":"sig"}]}]}
            """;
        var (encoded, error, _) = await EncodeInlineAsync(body, ct);

        await Assert.That(error).IsNull();
        await Assert.That(encoded!.Effects.Count(effect => effect == "lossy_thinking_omitted_from_prompt")).IsEqualTo(1);
        await Assert.That(encoded.Effects.Contains("lossy_interleaving_flattened")).IsFalse();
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
            var request = new ConversationRequest("claude-sonnet-5", "claude-sonnet-5") { OutputFormat = format };
            try
            {
                CopilotChatRequestEncoder.RequireExpressible(request);
            }
            catch (ConversationTranslationException exception)
            {
                ProxyError error = new AnthropicMessagesAdapter().MapTranslationFailure(exception, UpstreamWire.CopilotChat);
                await Assert.That(error.HttpStatus).IsEqualTo(400).Because(name);
                await Assert.That(error.Code).IsEqualTo("unsupported_output_config_format").Because(name);
                continue;
            }

            throw new InvalidDataException($"RequireExpressible accepted the unsupported {name} case.");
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
            catch (ConversationTranslationException exception)
            {
                return (null, new AnthropicMessagesAdapter().MapTranslationFailure(exception, UpstreamWire.CopilotChat));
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

    private static async Task<(CopilotChatEncodedRequest? Encoded, ProxyError? Error, ConversationRequest? Request)> EncodeInlineAsync(
        string body,
        CancellationToken ct,
        bool acceptToolReference = false)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        using var stream = new MemoryStream(bytes, writable: false);
        PipeReader pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe, ct);
            AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
                lease.Memory,
                "application/json",
                acceptToolReference);
            if (validation.Error is { } validationError)
            {
                return (null, validationError, null);
            }

            AnthropicMessagesRequestFacts facts = validation.Facts!;
            WireSelection selection = WireSelector.Select(
                ClientProtocol.AnthropicMessages,
                facts.GenericFacts,
                new ModelProfile(null));
            if (selection.Rejection is { } rejection)
            {
                return (null, rejection, null);
            }

            if (selection.Decision.Wire != UpstreamWire.CopilotChat)
            {
                throw new InvalidDataException("The inline request must route to Copilot Chat.");
            }

            ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
                lease,
                facts,
                facts.Model,
                new CopilotRequestContext());
            try
            {
                return (CopilotChatRequestEncoder.Encode(request), null, request);
            }
            catch (ConversationTranslationException exception)
            {
                return (null, new AnthropicMessagesAdapter().MapTranslationFailure(exception, UpstreamWire.CopilotChat), request);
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
        catch (ConversationTranslationException exception)
        {
            ProxyError error = new AnthropicMessagesAdapter().MapTranslationFailure(exception, UpstreamWire.CopilotChat);
            await Assert.That(error.HttpStatus).IsEqualTo(400).Because(name);
            await Assert.That(error.Code).IsEqualTo(expectedCode).Because(name);
            return;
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
