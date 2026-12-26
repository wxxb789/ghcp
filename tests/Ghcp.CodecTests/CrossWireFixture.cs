using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

internal static class CrossWireFixture
{
    private static readonly OpenAiChatAdapter ChatClient = new();
    private static readonly OpenAiResponsesAdapter ResponsesClient = new();
    private static readonly CopilotMessagesAdapter MessagesWire = new();

    internal static string DirectoryPath(params string[] parts) =>
        FixtureJson.FixtureDirectory(["CrossWire", .. parts]);

    internal static IEnumerable<string> Names(string directory, params string[] patterns)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string pattern in patterns)
        {
            foreach (string path in Directory.EnumerateFiles(DirectoryPath(directory), pattern).Order(StringComparer.Ordinal))
            {
                string file = Path.GetFileName(path);
                names.Add(file[..file.IndexOf('.')]);
            }
        }

        return names;
    }

    internal static async Task<RequestBufferLease> LeaseAsync(byte[] body, CancellationToken ct)
    {
        PipeReader pipe = PipeReader.Create(new MemoryStream(body), new StreamPipeReaderOptions(leaveOpen: true));
        return await RequestBufferLease.ReadAsync(pipe, ct);
    }

    internal static CopilotRequestContext Context(JsonElement headers)
    {
        var dictionary = new HeaderDictionary();
        if (headers.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in headers.EnumerateObject())
            {
                dictionary[property.Name] = property.Value.GetString();
            }
        }

        return CopilotRequestContext.Read(dictionary);
    }

    internal static async Task<ModelResolutionResult> ResolveAsync(
        JsonElement meta,
        string model,
        ModelResolutionScope scope,
        CancellationToken ct)
    {
        ModelResolver resolver = await ClaudeFamilyResolutionTests.CreateResolverAsync(
            meta.GetProperty("catalog"),
            default,
            ct);
        return resolver.Resolve(model, scope);
    }

    internal static JsonElement Meta(string path) =>
        Parse(File.ReadAllText(path, Encoding.UTF8));

    internal static JsonElement Parse(string text) =>
        JsonElement.Parse(text, new JsonDocumentOptions { MaxDepth = 1032 });

    internal static async Task<byte[]> ReadUpstreamAsync(string path, CancellationToken ct)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, ct);
        using JsonDocument document = FixtureJson.ReadDocument(path);
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("raw", out JsonElement raw))
        {
            return Encoding.UTF8.GetBytes(raw.GetString()!);
        }

        return bytes;
    }

    internal static Dictionary<string, int> EffectCounts(IEnumerable<string> effects) =>
        effects.GroupBy(static item => item, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.Ordinal);

    internal static Dictionary<string, int> ReadEffects(string path)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return counts;
        }

        using JsonDocument document = FixtureJson.ReadDocument(path);
        if (document.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                string name = item.GetString()!;
                counts[name] = counts.TryGetValue(name, out int count) ? count + 1 : 1;
            }
        }
        else
        {
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                counts[property.Name] = property.Value.GetInt32();
            }
        }

        return counts;
    }

    internal static async Task AssertEffectsAsync(
        string caseName,
        string path,
        IEnumerable<string> actualEffects,
        CancellationToken ct)
    {
        _ = ct;
        Dictionary<string, int> expected = ReadEffects(path);
        Dictionary<string, int> actual = EffectCounts(actualEffects);
        await Assert.That(FormatEffects(actual)).IsEqualTo(FormatEffects(expected)).Because(caseName + ": effects");
    }

    private static string FormatEffects(Dictionary<string, int> counts) =>
        string.Join("\n", counts.OrderBy(static item => item.Key, StringComparer.Ordinal).Select(static item => $"{item.Key}={item.Value}"));

    internal static async Task AssertErrorAsync(string caseName, ProxyError actual, JsonElement expected)
    {
        int status = expected.GetProperty("status").GetInt32();
        string type = expected.GetProperty("type").GetString()!;
        await Assert.That(actual.HttpStatus).IsEqualTo(status).Because($"{caseName}: status {actual.Message}");
        await Assert.That(ProxyErrorBody.TypeFor(actual)).IsEqualTo(type).Because($"{caseName}: type");
        await Assert.That(actual.Code ?? string.Empty).IsEqualTo(expected.TryGetProperty("code", out JsonElement code) ? code.GetString() ?? string.Empty : string.Empty)
            .Because($"{caseName}: code");
        string expectedMessage = expected.GetProperty("message").GetString()!;
        if (expectedMessage.Length > 0 && expectedMessage[0] == '~')
        {
            await Assert.That(actual.Message).Contains(expectedMessage[1..]).Because($"{caseName}: message");
        }
        else
        {
            await Assert.That(actual.Message).IsEqualTo(expectedMessage).Because($"{caseName}: message");
        }

        string? expectedParam = expected.TryGetProperty("param", out JsonElement param) && param.ValueKind == JsonValueKind.String
            ? param.GetString()
            : null;
        await Assert.That(actual.Param).IsEqualTo(expectedParam).Because($"{caseName}: param");
    }

    internal static async Task AssertCanonicalJsonAsync(string caseName, string actual, string expectedPath, CancellationToken ct)
    {
        string expectedText = await File.ReadAllTextAsync(expectedPath, ct);
        bool equal = FixtureJson.CanonicalEqual(Parse(actual), Parse(expectedText));
        await Assert.That(equal).IsTrue().Because($"{caseName}: actual {actual} expected {expectedText}");
    }

    internal static async Task AssertCanonicalJsonAsync(string caseName, string actual, JsonElement expected)
    {
        bool equal = FixtureJson.CanonicalEqual(Parse(actual), expected);
        await Assert.That(equal).IsTrue().Because($"{caseName}: actual {actual} expected {expected.GetRawText()}");
    }

    internal static async Task AssertEffectsJsonAsync(
        string caseName,
        IEnumerable<string> actualEffects,
        JsonElement expected)
    {
        var expectedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (expected.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in expected.EnumerateArray())
            {
                string name = item.GetString()!;
                expectedCounts[name] = expectedCounts.TryGetValue(name, out int count) ? count + 1 : 1;
            }
        }
        else
        {
            foreach (JsonProperty property in expected.EnumerateObject())
            {
                expectedCounts[property.Name] = property.Value.GetInt32();
            }
        }

        await Assert.That(FormatEffects(EffectCounts(actualEffects))).IsEqualTo(FormatEffects(expectedCounts)).Because(caseName + ": effects");
    }

    internal static async Task<CrossWireRequestRun> RunChatToResponsesRequestAsync(
        byte[] body,
        JsonElement meta,
        CancellationToken ct)
    {
        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.ValidateTranslated(body, "application/json");
        if (validation.Error is { } validationError)
        {
            return new CrossWireRequestRun(null, new Dictionary<string, string>(), [], validationError);
        }

        OpenAiChatRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = await ResolveAsync(meta, facts.Model, ModelResolutionScope.Chat, ct);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        CopilotRequestContext context = Context(meta.GetProperty("headers"));
        using RequestBufferLease lease = await LeaseAsync(body, ct);
        var effects = new List<string>();
        try
        {
            OpenAiChatDecoded decoded = ChatClient.Decode(
                lease,
                facts,
                profile,
                resolution.ResolvedModel,
                context,
                UpstreamWire.CopilotResponses);
            effects.AddRange(decoded.Effects);
            CopilotResponsesEncodedRequest encoded = new CopilotResponsesAdapter().Encode(decoded.Request, profile);
            effects.AddRange(encoded.Effects);
            CopilotResponsesPatchPlan plan = new CopilotResponsesAdapter().BuildTranslated(encoded.Facts, profile, context);
            effects.AddRange(plan.Effects);
            // The translated plan applies the 0009 shaping ops to the encoded body.
            using var buffer = new JsonRewriteBuffer(Math.Max(256, encoded.Body.Length + 64));
            JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
                encoded.Body,
                plan.RequestOps,
                facts.GenericFacts,
                headers: null,
                buffer);
            byte[] bodyBytes = (rewritten.BodyChanged ? rewritten.Body : encoded.Body).ToArray();
            return new CrossWireRequestRun(bodyBytes, plan.Headers, effects, null);
        }
        catch (ProxyErrorException exception)
        {
            return new CrossWireRequestRun(null, new Dictionary<string, string>(), effects, exception.Error);
        }
        catch (ConversationTranslationException exception)
        {
            return new CrossWireRequestRun(
                null,
                new Dictionary<string, string>(),
                effects,
                ChatClient.MapTranslationFailure(exception, UpstreamWire.CopilotResponses));
        }
    }

    internal static async Task<CrossWireRequestRun> RunChatToMessagesRequestAsync(
        byte[] body,
        JsonElement meta,
        CancellationToken ct)
    {
        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.ValidateTranslated(body, "application/json");
        if (validation.Error is { } validationError)
        {
            return new CrossWireRequestRun(null, new Dictionary<string, string>(), [], validationError);
        }

        OpenAiChatRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = await ResolveAsync(meta, facts.Model, ModelResolutionScope.Chat, ct);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        CopilotRequestContext context = Context(meta.GetProperty("headers"));
        using RequestBufferLease lease = await LeaseAsync(body, ct);
        var effects = new List<string>();
        try
        {
            OpenAiChatDecoded decoded = ChatClient.Decode(
                lease,
                facts,
                profile,
                resolution.ResolvedModel,
                context,
                UpstreamWire.CopilotMessages);
            effects.AddRange(decoded.Effects);
            CopilotMessagesEncodedRequest encoded = MessagesWire.Encode(decoded.Request, profile);
            effects.AddRange(encoded.Effects);
            return new CrossWireRequestRun(encoded.Body.ToArray(), encoded.Headers, effects, null);
        }
        catch (ProxyErrorException exception)
        {
            return new CrossWireRequestRun(null, new Dictionary<string, string>(), effects, exception.Error);
        }
        catch (ConversationTranslationException exception)
        {
            return new CrossWireRequestRun(
                null,
                new Dictionary<string, string>(),
                effects,
                ChatClient.MapTranslationFailure(exception, UpstreamWire.CopilotMessages));
        }
    }

    internal static async Task<CrossWireRequestRun> RunResponsesToMessagesRequestAsync(
        byte[] body,
        JsonElement meta,
        CancellationToken ct)
    {
        bool useFunctionApplyPatch = !meta.TryGetProperty("useFunctionApplyPatch", out JsonElement flag)
            || flag.GetBoolean();
        OpenAiResponsesValidationResult validation =
            OpenAiResponsesRequestValidator.Validate(body, "application/json", useFunctionApplyPatch);
        if (validation.Error is { } validationError)
        {
            return new CrossWireRequestRun(null, new Dictionary<string, string>(), [], validationError);
        }

        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = await ResolveAsync(meta, facts.Model, ModelResolutionScope.Responses, ct);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        CopilotRequestContext context = Context(meta.GetProperty("headers"));
        using RequestBufferLease lease = await LeaseAsync(body, ct);
        try
        {
            ResponsesMessagesEncoded encoded = ResponsesMessagesRequest.Encode(
                lease,
                facts,
                profile,
                resolution,
                context,
                useFunctionApplyPatch);
            return new CrossWireRequestRun(
                encoded.Encoded.Body.ToArray(),
                encoded.Encoded.Headers,
                encoded.Effects,
                null,
                encoded.Context);
        }
        catch (ProxyErrorException exception)
        {
            return new CrossWireRequestRun(null, new Dictionary<string, string>(), [], exception.Error);
        }
    }

    internal static async Task<(byte[]? Body, ProxyError? Error, List<string> Effects)> RunChatToResponsesResponseAsync(
        byte[] upstream,
        JsonElement meta,
        CancellationToken ct)
    {
        _ = ct;
        var effects = new List<string>();
        try
        {
            ConversationResponse response = CopilotResponsesResponseDecoder.Decode(
                upstream,
                effects,
                ClientProtocol.OpenAiChat);
            var context = new OpenAiChatResponseContext(
                meta.TryGetProperty("includeUsage", out JsonElement include) && include.GetBoolean());
            byte[] body = ChatClient.EncodeResponse(response, context);
            return (body, null, effects);
        }
        catch (ProxyErrorException exception)
        {
            return (null, exception.Error, effects);
        }
    }

    internal static async Task<(byte[] Output, ProxyError? Error, List<string> Effects)> RunChatToResponsesStreamAsync(
        byte[] upstream,
        JsonElement meta,
        CancellationToken ct)
    {
        _ = ct;
        var effects = new List<string>();
        var output = new ArrayBufferWriter<byte>(1024);
        bool includeUsage = meta.TryGetProperty("includeUsage", out JsonElement include) && include.GetBoolean();
        ProxyError? error = null;
        var encoder = ChatClient.CreateStreamEncoder(output, new OpenAiChatResponseContext(includeUsage));
        _ = await CopilotResponsesSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(new MemoryStream(upstream)),
            item =>
            {
                error ??= item.Kind == ConversationStreamEventKind.StreamFailed ? item.Error : null;
                encoder.Write(item);
            },
            _ => ValueTask.FromResult(new FlushResult(false, false)),
            CancellationToken.None,
            flushFinal: null,
            client: ClientProtocol.OpenAiChat);

        return (output.WrittenSpan.ToArray(), error, effects);
    }

    internal static async Task<(byte[]? Body, ProxyError? Error, List<string> Effects)> RunChatToMessagesResponseAsync(
        byte[] upstream,
        JsonElement meta,
        CancellationToken ct)
    {
        _ = ct;
        var effects = new List<string>();
        try
        {
            ConversationResponse response = CopilotMessagesResponseDecoder.Decode(upstream, effects);
            var context = new OpenAiChatResponseContext(
                meta.TryGetProperty("includeUsage", out JsonElement include) && include.GetBoolean());
            byte[] body = ChatClient.EncodeResponse(response, context);
            return (body, null, effects);
        }
        catch (ProxyErrorException exception)
        {
            return (null, exception.Error, effects);
        }
    }

    internal static async Task<(byte[] Output, ProxyError? Error, List<string> Effects)> RunChatToMessagesStreamAsync(
        byte[] upstream,
        JsonElement meta,
        CancellationToken ct)
    {
        _ = ct;
        var effects = new List<string>();
        var output = new ArrayBufferWriter<byte>(1024);
        bool includeUsage = meta.TryGetProperty("includeUsage", out JsonElement include) && include.GetBoolean();
        ProxyError? error = null;
        var encoder = ChatClient.CreateStreamEncoder(output, new OpenAiChatResponseContext(includeUsage));
        _ = await CopilotMessagesSseDecoder.DecodeAsync(
            _ => Task.FromResult<Stream>(new MemoryStream(upstream)),
            item =>
            {
                error ??= item.Kind == ConversationStreamEventKind.StreamFailed ? item.Error : null;
                encoder.Write(item);
            },
            _ => ValueTask.FromResult(new FlushResult(false, false)),
            CancellationToken.None);

        return (output.WrittenSpan.ToArray(), error, effects);
    }

    internal static async Task<(byte[]? Body, ProxyError? Error, List<string> Effects)> RunResponsesToMessagesResponseAsync(
        byte[] upstream,
        JsonElement meta,
        CancellationToken ct)
    {
        byte[] requestBody = Encoding.UTF8.GetBytes(meta.GetProperty("request").GetRawText());
        CrossWireRequestRun request = await RunResponsesToMessagesRequestAsync(requestBody, meta, ct);
        if (request.Error is not null || request.BridgeContext is null)
        {
            throw new InvalidOperationException("ResponsesToMessages response fixture request failed: " + request.Error?.Message);
        }

        var effects = new List<string>();
        try
        {
            ConversationResponse response = CopilotMessagesResponseDecoder.Decode(upstream, effects);
            byte[] body = ResponsesClient.EncodeResponse(response, request.BridgeContext);
            return (body, null, effects);
        }
        catch (ProxyErrorException exception)
        {
            return (null, exception.Error, effects);
        }
    }

    internal static async Task<(byte[] Output, ProxyError? Error, List<string> Effects)> RunResponsesToMessagesStreamAsync(
        byte[] upstream,
        JsonElement meta,
        CancellationToken ct)
    {
        byte[] requestBody = Encoding.UTF8.GetBytes(meta.GetProperty("request").GetRawText());
        CrossWireRequestRun request = await RunResponsesToMessagesRequestAsync(requestBody, meta, ct);
        if (request.Error is not null || request.BridgeContext is null)
        {
            throw new InvalidOperationException("ResponsesToMessages stream fixture request failed: " + request.Error?.Message);
        }

        var effects = new List<string>();
        var output = new ArrayBufferWriter<byte>(1024);
        ProxyError? error = null;
        using (var encoder = ResponsesClient.CreateStreamEncoder(output, request.BridgeContext))
        {
            _ = await CopilotMessagesSseDecoder.DecodeAsync(
                _ => Task.FromResult<Stream>(new MemoryStream(upstream)),
                item =>
                {
                    error ??= item.Kind == ConversationStreamEventKind.StreamFailed ? item.Error : null;
                    encoder.Write(item);
                },
                _ => ValueTask.FromResult(new FlushResult(false, false)),
                CancellationToken.None);
        }

        return (output.WrittenSpan.ToArray(), error, effects);
    }

    internal static string Normalize(string text)
    {
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        string trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            JsonNode node = JsonNode.Parse(text)!;
            NormalizeNode(node, replacements, counters);
            return node.ToJsonString();
        }

        var lines = new List<string>();
        foreach (string line in text.Split('\n'))
        {
            string normalized = line;
            foreach (string prefix in new[] { "data: " })
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal) && line.Length > prefix.Length)
                {
                    string payload = line[prefix.Length..];
                    if (payload == "[DONE]")
                    {
                        break;
                    }

                    try
                    {
                        if (JsonNode.Parse(payload) is { } node)
                        {
                            NormalizeNode(node, replacements, counters);
                            normalized = prefix + node.ToJsonString();
                        }
                    }
                    catch (JsonException)
                    {
                    }
                }
            }

            lines.Add(normalized);
        }

        return string.Join('\n', lines);
    }

    private static void NormalizeNode(
        JsonNode node,
        Dictionary<string, string> replacements,
        Dictionary<string, int> counters)
    {
        if (node is JsonObject obj)
        {
            foreach (string name in obj.Select(static property => property.Key).ToList())
            {
                JsonNode? value = obj[name];
                if (name is "created" or "created_at" && value is JsonValue created && created.TryGetValue<long>(out _))
                {
                    obj[name] = 1700000000;
                    continue;
                }

                if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text)
                    && GeneratedIdPrefix(text) is { } prefix)
                {
                    obj[name] = NormalizeGeneratedId(text, prefix, replacements, counters);
                    continue;
                }

                if (value is not null)
                {
                    NormalizeNode(value, replacements, counters);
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
                    array[index] = NormalizeGeneratedId(text, prefix, replacements, counters);
                }
                else if (value is not null)
                {
                    NormalizeNode(value, replacements, counters);
                }
            }
        }
    }

    private static string NormalizeGeneratedId(
        string raw,
        string prefix,
        Dictionary<string, string> replacements,
        Dictionary<string, int> counters)
    {
        if (replacements.TryGetValue(raw, out string? existing))
        {
            return existing;
        }

        counters.TryGetValue(prefix, out int next);
        next++;
        counters[prefix] = next;
        string placeholder = $"{prefix}_fixture_{next}";
        replacements[raw] = placeholder;
        return placeholder;
    }

    private static string? GeneratedIdPrefix(string text)
    {
        int underscore = text.IndexOf('_');
        if (underscore <= 0 || text.Length - underscore - 1 != 24)
        {
            return null;
        }

        string prefix = text[..underscore];
        if (prefix is not ("resp" or "msg" or "fc" or "ctc" or "rs"))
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

    internal static List<(string Event, string Data)> Events(byte[] sse)
    {
        var events = new List<(string Event, string Data)>();
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(sse));
        while (frames.TryRead(ref reader, out SseFrame frame, isFinalBlock: true))
        {
            string data = Encoding.UTF8.GetString(frame.Data.Span);
            events.Add((frame.Event ?? string.Empty, data));
        }

        return events;
    }

    internal static async Task AssertSameStreamAsync(string caseName, string actual, string expectedPath, CancellationToken ct)
    {
        if (expectedPath.EndsWith(".expected.chat.sse", StringComparison.Ordinal))
        {
            await AssertChatStreamChunksAsync(caseName, actual);
        }

        string expected = await File.ReadAllTextAsync(expectedPath, ct);
        List<(string Event, string Data)> actualEvents = Events(Encoding.UTF8.GetBytes(Normalize(actual)));
        List<(string Event, string Data)> expectedEvents = Events(Encoding.UTF8.GetBytes(Normalize(expected)));
        await AssertSameEventsAsync(caseName, actualEvents, expectedEvents);
    }

    internal static async Task AssertChatStreamChunksAsync(string caseName, string actual)
    {
        var seenOrdinals = new HashSet<int>();
        int nextOrdinal = 0;
        int toolLanes = 0;
        string? finishReason = null;
        var decoder = new CopilotChatSseDecoder();
        var events = new List<ConversationStreamEvent>();
        foreach ((_, string data) in Events(Encoding.UTF8.GetBytes(actual)))
        {
            if (data == "[DONE]")
            {
                decoder.Complete(events.Add);
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(data);
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("choices", out JsonElement choices))
            {
                await Assert.That(choices.GetArrayLength()).IsLessThanOrEqualTo(1).Because(caseName + ": choices");
                if (choices.GetArrayLength() == 1)
                {
                    JsonElement choice = choices[0];
                    await Assert.That(choice.TryGetProperty("tool_calls", out _)).IsFalse()
                        .Because(caseName + ": tool_calls must be inside delta");
                    await Assert.That(choice.TryGetProperty("delta", out JsonElement delta)).IsTrue()
                        .Because(caseName + ": chunk has no delta");
                    await Assert.That(delta.ValueKind).IsEqualTo(JsonValueKind.Object)
                        .Because(caseName + ": delta must be an object");
                    if (delta.TryGetProperty("tool_calls", out JsonElement toolCalls))
                    {
                        await Assert.That(toolCalls.ValueKind).IsEqualTo(JsonValueKind.Array)
                            .Because(caseName + ": delta.tool_calls must be an array");
                        foreach (JsonElement tool in toolCalls.EnumerateArray())
                        {
                            int index = tool.GetProperty("index").GetInt32();
                            if (seenOrdinals.Add(index))
                            {
                                await Assert.That(index).IsEqualTo(nextOrdinal)
                                    .Because(caseName + ": tool lanes must be dense 0-based ordinals");
                                nextOrdinal++;
                                toolLanes++;
                                await Assert.That(tool.TryGetProperty("id", out JsonElement id) && id.GetString() is { Length: > 0 })
                                    .IsTrue().Because(caseName + ": opening tool delta must carry id");
                                await Assert.That(tool.GetProperty("type").GetString()).IsEqualTo("function")
                                    .Because(caseName + ": tool type");
                                JsonElement function = tool.GetProperty("function");
                                await Assert.That(function.GetProperty("name").GetString() is { Length: > 0 })
                                    .IsTrue().Because(caseName + ": opening tool delta must carry name");
                                await Assert.That(function.GetProperty("arguments").ValueKind).IsEqualTo(JsonValueKind.String)
                                    .Because(caseName + ": opening tool delta must carry arguments");
                            }
                        }
                    }

                    if (choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String)
                    {
                        finishReason = finish.GetString();
                    }
                }
            }

            decoder.DecodeFrame(Encoding.UTF8.GetBytes(data), events.Add);
        }

        decoder.Complete(events.Add);
        await Assert.That(events.Any(static item => item.Kind == ConversationStreamEventKind.StreamFailed)).IsFalse()
            .Because(caseName + ": Chat decoder rejected the emitted stream");
        if (finishReason == "tool_calls")
        {
            await Assert.That(toolLanes).IsGreaterThan(0).Because(caseName + ": finish tool_calls with no tool chunk");
            await Assert.That(events.Any(static item => item.Kind == ConversationStreamEventKind.ToolArgumentsDelta))
                .IsTrue().Because(caseName + ": Chat decoder lost streamed tool arguments");
            await Assert.That(events.Any(static item => item.Kind == ConversationStreamEventKind.PartStarted
                && item.PartKind == ConversationStreamPartKind.ToolCall))
                .IsTrue().Because(caseName + ": Chat decoder lost tool lane");
        }
    }

    internal static async Task AssertSameEventsAsync(
        string caseName,
        List<(string Event, string Data)> actual,
        List<(string Event, string Data)> expected)
    {
        await Assert.That(actual.Count).IsEqualTo(expected.Count)
            .Because($"{caseName}: actual {Describe(actual)} expected {Describe(expected)}");
        for (int index = 0; index < expected.Count; index++)
        {
            await Assert.That(actual[index].Event).IsEqualTo(expected[index].Event)
                .Because($"{caseName}: event {index}");
            string actualData = actual[index].Data;
            string expectedData = expected[index].Data;
            bool equal = actualData == expectedData
                || FixtureJson.CanonicalEqual(Parse(actualData), Parse(expectedData));
            await Assert.That(equal).IsTrue()
                .Because($"{caseName}: event {index} {expected[index].Event}\nactual {actualData}\nexpected {expectedData}");
        }
    }

    private static string Describe(List<(string Event, string Data)> events) =>
        string.Join("\n", events.Select(static item => $"{item.Event}: {item.Data}"));
}
