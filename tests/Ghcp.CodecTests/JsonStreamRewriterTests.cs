using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class JsonStreamRewriterTests
{
    private static JsonRewriteResult Apply(string json, params JsonRewriteOp[] ops) =>
        JsonStreamRewriter.Rewrite(Encoding.UTF8.GetBytes(json), ops);

    private static async Task AssertRewrittenAsync(string json, string expectedJson, params JsonRewriteOp[] ops)
    {
        JsonRewriteResult result = Apply(json, ops);
        await Assert.That(result.BodyChanged).IsTrue();
        string actual = Encoding.UTF8.GetString(result.Body.Span);
        await Assert.That(FixtureJson.CanonicalEqual(actual, expectedJson))
            .IsTrue()
            .Because($"actual {actual} expected {expectedJson}");
    }

    private static async Task AssertIdentityAsync(string json, params JsonRewriteOp[] ops)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        JsonRewriteResult result = JsonStreamRewriter.Rewrite(bytes, ops);
        await Assert.That(result.BodyChanged).IsFalse();
        await Assert.That(result.Body.Span.SequenceEqual(bytes)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SetAtPathAddsATopLevelKey(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"model":"m"}""",
            """{"model":"m","reasoning_effort":"low"}""",
            JsonRewriteOp.SetAtPath("reasoning_effort", JsonRewriteValue.Text("low")));
    }

    [Test, Timeout(10_000)]
    public async Task SetAtPathReplacesAnExistingKey(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"model":"m","stream":true}""",
            """{"model":"m","stream":false}""",
            JsonRewriteOp.SetAtPath("stream", JsonRewriteValue.Boolean(false)));
    }

    [Test, Timeout(10_000)]
    public async Task SetAtPathCreatesNestedObjectsInArrays(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"messages":[{"role":"user","content":"x"}]}""",
            """{"messages":[{"role":"user","content":"x","copilot_cache_control":{"type":"ephemeral"}}]}""",
            JsonRewriteOp.SetAtPath("messages[0].copilot_cache_control", JsonRewriteValue.FromRawJson("{\"type\":\"ephemeral\"}")));
    }

    [Test, Timeout(10_000)]
    public async Task SetAtPathWildcardSetsEveryElement(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"messages":[{"role":"user"},{"role":"assistant"}]}""",
            """{"messages":[{"role":"user","copilot_cache_control":{"type":"ephemeral"}},{"role":"assistant","copilot_cache_control":{"type":"ephemeral"}}]}""",
            JsonRewriteOp.SetAtPath("messages[*].copilot_cache_control", JsonRewriteValue.FromRawJson("{\"type\":\"ephemeral\"}")));
    }

    [Test, Timeout(10_000)]
    public async Task SetAtPathOutOfRangeArrayIndexIsANoOp(CancellationToken ct)
    {
        await AssertIdentityAsync(
            """{"messages":[{"role":"user"}]}""",
            JsonRewriteOp.SetAtPath("messages[2].x", JsonRewriteValue.Boolean(true)));
    }

    [Test, Timeout(10_000)]
    public async Task RemoveAtPathRemovesATopLevelKey(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"model":"m","extra":1}""",
            """{"model":"m"}""",
            JsonRewriteOp.RemoveAtPath("extra"));
    }

    [Test, Timeout(10_000)]
    public async Task RemoveAtPathWildcardRemovesAPropertyFromEveryElement(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"choices":[{"message":{"role":"assistant","tool_calls":null}},{"message":{"role":"assistant","tool_calls":null}},{"message":{"role":"assistant","tool_calls":[]}}]}""",
            """{"choices":[{"message":{"role":"assistant"}},{"message":{"role":"assistant"}},{"message":{"role":"assistant","tool_calls":[]}}]}""",
            JsonRewriteOp.RemoveAtPath("choices[*].message.tool_calls", JsonPatchPredicate.Null));
    }

    [Test, Timeout(10_000)]
    public async Task RemoveAtPathNullPredicateKeepsNonNullValues(CancellationToken ct)
    {
        await AssertIdentityAsync(
            """{"a":0,"b":"","c":false}""",
            JsonRewriteOp.RemoveAtPath("a", JsonPatchPredicate.Null),
            JsonRewriteOp.RemoveAtPath("b", JsonPatchPredicate.Null),
            JsonRewriteOp.RemoveAtPath("c", JsonPatchPredicate.Null));
    }

    [Test, Timeout(10_000)]
    public async Task RemoveAtPathFalsyPredicateDropsFalsyValuesAndKeepsEmptyCollections(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"a":null,"b":false,"c":0,"d":"","e":[],"f":{}}""",
            """{"e":[],"f":{}}""",
            JsonRewriteOp.RemoveAtPath("a", JsonPatchPredicate.Falsy),
            JsonRewriteOp.RemoveAtPath("b", JsonPatchPredicate.Falsy),
            JsonRewriteOp.RemoveAtPath("c", JsonPatchPredicate.Falsy),
            JsonRewriteOp.RemoveAtPath("d", JsonPatchPredicate.Falsy),
            JsonRewriteOp.RemoveAtPath("e", JsonPatchPredicate.Falsy),
            JsonRewriteOp.RemoveAtPath("f", JsonPatchPredicate.Falsy));
    }

    [Test, Timeout(10_000)]
    public async Task CurrentSpellingPresentRemovesLegacyKeyOnlyWhenCurrentIsNonNull(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"max_tokens":5,"max_completion_tokens":7}""",
            """{"max_completion_tokens":7}""",
            JsonRewriteOp.RemoveAtPath("max_tokens", JsonPatchPredicate.CurrentSpellingPresent));

        await AssertIdentityAsync(
            """{"max_tokens":5,"max_completion_tokens":null}""",
            JsonRewriteOp.RemoveAtPath("max_tokens", JsonPatchPredicate.CurrentSpellingPresent));
    }

    [Test, Timeout(10_000)]
    public async Task ChatEmptyToolCallsRemovesOnlyEmptyArrays(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"tool_calls":[],"other":null}""",
            """{"other":null}""",
            JsonRewriteOp.RemoveAtPath("tool_calls", JsonPatchPredicate.ChatEmptyToolCalls));

        await AssertIdentityAsync(
            """{"tool_calls":[{"id":"a"}]}""",
            JsonRewriteOp.RemoveAtPath("tool_calls", JsonPatchPredicate.ChatEmptyToolCalls));
    }

    [Test, Timeout(10_000)]
    [Arguments("null")]
    [Arguments("false")]
    [Arguments("0")]
    [Arguments("\"\"")]
    [Arguments("\"developer\"")]
    public async Task ChatDeltaRoleDroppedRemovesFalsyAndDeveloper(string literal, CancellationToken ct)
    {
        await AssertRewrittenAsync(
            $"{{\"role\":{literal},\"content\":\"a\"}}",
            """{"content":"a"}""",
            JsonRewriteOp.RemoveAtPath("role", JsonPatchPredicate.ChatDeltaRoleDropped));
    }

    [Test, Timeout(10_000)]
    [Arguments("\"assistant\"")]
    [Arguments("[]")]
    [Arguments("{}")]
    [Arguments("true")]
    public async Task ChatDeltaRoleDroppedKeepsTruthyAndNonDeveloperValues(string literal, CancellationToken ct)
    {
        await AssertIdentityAsync(
            $"{{\"role\":{literal},\"content\":\"a\"}}",
            JsonRewriteOp.RemoveAtPath("role", JsonPatchPredicate.ChatDeltaRoleDropped));
    }

    [Test, Timeout(10_000)]
    public async Task RenameKeyWithoutTargetRenamesInPlace(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"model":"m","max_tokens":5}""",
            """{"model":"m","max_completion_tokens":5}""",
            JsonRewriteOp.RenameKey("max_tokens", "max_completion_tokens"));
    }

    [Test, Timeout(10_000)]
    public async Task RenameKeyWithTargetPresentOverwritesTheTarget(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"model":"m","functions":[],"tools":null}""",
            """{"model":"m","tools":[]}""",
            JsonRewriteOp.RenameKey("functions", "tools"));
    }

    [Test, Timeout(10_000)]
    public async Task RenameKeyWithoutSourceIsANoOp(CancellationToken ct)
    {
        await AssertIdentityAsync(
            """{"model":"m"}""",
            JsonRewriteOp.RenameKey("max_tokens", "max_completion_tokens"));
    }

    [Test, Timeout(10_000)]
    public async Task ProjectObjectDropsKeysAtTheTopLevel(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"model":"m","messages":[],"extra":1,"nested":{"a":1}}""",
            """{"model":"m","messages":[]}""",
            JsonRewriteOp.ProjectObject(string.Empty, ["model", "messages"]));
    }

    [Test, Timeout(10_000)]
    public async Task ProjectObjectDropsKeysAtThreeDepthsThroughWildcards(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"choices":[{"index":0,"extra_choice":1,"message":{"role":"assistant","content":"x","reasoning_text":"t","extra":2}},{"index":1,"message":{"role":"user","content":null,"extra":3}}]}""",
            """{"choices":[{"index":0,"message":{"role":"assistant","content":"x"}},{"index":1,"message":{"role":"user","content":null}}]}""",
            JsonRewriteOp.ProjectObject(string.Empty, ["choices"]),
            JsonRewriteOp.ProjectObject("choices[*]", ["index", "message"]),
            JsonRewriteOp.ProjectObject("choices[*].message", ["role", "content"]));
    }

    [Test, Timeout(10_000)]
    public async Task ProjectObjectTurnsANonObjectTargetIntoAnEmptyObject(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"choices":[{"delta":5},{"delta":{"content":"a","extra":1}}]}""",
            """{"choices":[{"delta":{}},{"delta":{"content":"a"}}]}""",
            JsonRewriteOp.ProjectObject("choices[*].delta", ["role", "content"]));
    }

    [Test, Timeout(10_000)]
    public async Task ReplaceSubtreeStopConvertsAStringToAnArray(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"stop":"END"}""",
            """{"stop":["END"]}""",
            JsonRewriteOp.ReplaceSubtree("stop", JsonSubtreeProducer.ChatStopToArray));
    }

    [Test, Timeout(10_000)]
    public async Task AnOpRunsOnProducerOutputInListOrder(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"functions":[{"name":"f","description":"d","parameters":{},"strict":true}]}""",
            """{"tools":[{"type":"function","function":{"name":"f"}}]}""",
            JsonRewriteOp.RenameKey("functions", "tools"),
            JsonRewriteOp.ReplaceSubtree("tools", JsonSubtreeProducer.ChatLegacyFunctionsToTools),
            JsonRewriteOp.ProjectObject("tools[*].function", ["name"]));
    }

    [Test, Timeout(10_000)]
    public async Task LegacyFunctionMessageUsesPairingFacts(CancellationToken ct)
    {
        const string json = """{"messages":[{"role":"assistant","content":null,"function_call":{"name":"f","arguments":"{}"}}]}""";
        var facts = new RequestFacts();
        facts.SetValue("messages[0]", "call_id", "call_fn_0");
        facts.SetValue("messages[0]", "legacy_kind", "assistant");
        JsonRewriteResult result = JsonStreamRewriter.Rewrite(
            Encoding.UTF8.GetBytes(json),
            [JsonRewriteOp.ReplaceSubtree("messages[0]", JsonSubtreeProducer.ChatLegacyFunctionMessage)],
            facts);
        string actual = Encoding.UTF8.GetString(result.Body.Span);
        await Assert.That(FixtureJson.CanonicalEqual(
            actual,
            """{"messages":[{"role":"assistant","content":null,"tool_calls":[{"id":"call_fn_0","type":"function","function":{"name":"f","arguments":"{}"}}]}]}""")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RemoveArrayElementsWhereRemovesFirstMiddleAndLastMatches(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"messages":[{"role":"user","content":""},{"role":"user","content":"keep1"},{"role":"user","content":""},{"role":"user","content":"keep2"},{"role":"user","content":""}]}""",
            """{"messages":[{"role":"user","content":"keep1"},{"role":"user","content":"keep2"}]}""",
            JsonRewriteOp.RemoveArrayElementsWhere("messages", JsonPatchPredicate.SubagentMarkerEmptied));
    }

    [Test, Timeout(10_000)]
    public async Task RemoveArrayElementsWhereRemovesAllMatches(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"messages":[{"role":"user","content":""},{"role":"user","content":[]}]}""",
            """{"messages":[]}""",
            JsonRewriteOp.RemoveArrayElementsWhere("messages", JsonPatchPredicate.SubagentMarkerEmptied));
    }

    [Test, Timeout(10_000)]
    public async Task RemoveArrayElementsWhereRemovesEmptyTextPartsFromContentArrays(CancellationToken ct)
    {
        await AssertRewrittenAsync(
            """{"messages":[{"role":"user","content":[{"type":"text","text":""},{"type":"text","text":"keep"},{"type":"text","text":""}]}]}""",
            """{"messages":[{"role":"user","content":[{"type":"text","text":"keep"}]}]}""",
            JsonRewriteOp.RemoveArrayElementsWhere("messages[0].content", JsonPatchPredicate.SubagentMarkerEmptied));
    }

    [Test, Timeout(10_000)]
    public async Task RemoveArrayElementsWhereWithoutMatchesIsIdentity(CancellationToken ct)
    {
        await AssertIdentityAsync(
            """{"messages":[{"role":"user","content":"keep"}]}""",
            JsonRewriteOp.RemoveArrayElementsWhere("messages", JsonPatchPredicate.SubagentMarkerEmptied));
    }

    [Test, Timeout(10_000)]
    public async Task MarkerEmptiedRemovalSeesAnEarlierSetInsideTheElement(CancellationToken ct)
    {
        // The element's source bytes carry no empty text, null, empty array or marker; the earlier set
        // creates the empty text, so the removal has to decide on the applied bytes (stream == DOM).
        const string json = """{"messages":[{"role":"user","content":[{"type":"text","text":"x"}]},{"role":"user","content":"keep"}]}""";
        JsonRewriteOp[] ops =
        [
            JsonRewriteOp.SetAtPath("messages[0].content[0].text", JsonRewriteValue.Text(string.Empty)),
            JsonRewriteOp.RemoveArrayElementsWhere("messages", JsonPatchPredicate.SubagentMarkerEmptied),
        ];
        const string expected = """{"messages":[{"role":"user","content":"keep"}]}""";
        await AssertStreamMatchesDomAsync(json, expected, ops);
    }

    [Test, Timeout(10_000)]
    public async Task PlaceholderThinkingRemovalSeesAnEarlierSetInsideTheElement(CancellationToken ct)
    {
        // Same shape for the other large predicate: the part is a plain text part until the set writes
        // type "thinking", and its source bytes never spell the token the filter looks for.
        const string json = """{"messages":[{"role":"assistant","content":[{"type":"text","text":"Thinking..."},{"type":"text","text":"keep"}]}]}""";
        JsonRewriteOp[] ops =
        [
            JsonRewriteOp.SetAtPath("messages[0].content[0].type", JsonRewriteValue.Text("thinking")),
            JsonRewriteOp.RemoveArrayElementsWhere("messages[0].content", JsonPatchPredicate.MessagesPlaceholderThinking),
        ];
        const string expected = """{"messages":[{"role":"assistant","content":[{"type":"text","text":"keep"}]}]}""";
        await AssertStreamMatchesDomAsync(json, expected, ops);
    }

    [Test, Timeout(10_000)]
    public async Task RemoveAtPathFindsAPropertyNameTheSourceSpellsWithASlashEscape(CancellationToken ct)
    {
        // A configured Responses parameter name can contain '/', which a client may spell as \/.
        string json = "{\"a\":{\"b\\/c\":1,\"pad\":\"" + new string('p', 300) + "\"}}";
        await AssertStreamMatchesDomAsync(
            json,
            "{\"a\":{\"pad\":\"" + new string('p', 300) + "\"}}",
            JsonRewriteOp.RemoveAtPath("a.b/c"));
    }

    private static async Task AssertStreamMatchesDomAsync(string json, string expected, params JsonRewriteOp[] ops)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        JsonRewriteResult stream = JsonStreamRewriter.Rewrite(bytes, ops);
        JsonRewriteNode root = JsonRewriteParser.Parse(bytes, rejectDuplicateKeys: false).Root!;
        JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(root, bytes, hadBom: false, ops);
        await Assert.That(FixtureJson.CanonicalEqual(Encoding.UTF8.GetString(dom.Body.Span), expected))
            .IsTrue()
            .Because($"dom {Encoding.UTF8.GetString(dom.Body.Span)}");
        await Assert.That(FixtureJson.CanonicalEqual(Encoding.UTF8.GetString(stream.Body.Span), expected))
            .IsTrue()
            .Because($"stream {Encoding.UTF8.GetString(stream.Body.Span)}");
    }

    [Test, Timeout(10_000)]
    public async Task RewriteStringStripsTheMarkerAndKeepsEscapes(CancellationToken ct)
    {
        JsonRewriteResult result = Apply(
            """{"text":"a\u0041 __SUBAGENT_MARKER__{\"session_id\":\"s\"} \"b\" \\ c\u00e9"}""",
            JsonRewriteOp.RewriteString("text", JsonStringTransform.SubagentMarkerStrip));
        using JsonDocument document = JsonDocument.Parse(result.Body);
        string text = document.RootElement.GetProperty("text").GetString()!;
        await Assert.That(text).IsEqualTo("aA\n\"b\" \\ c\u00e9");
    }

    [Test, Timeout(10_000)]
    public async Task RewriteStringWithoutMarkerIsIdentity(CancellationToken ct)
    {
        await AssertIdentityAsync(
            """{"text":"plain \u0041"}""",
            JsonRewriteOp.RewriteString("text", JsonStringTransform.SubagentMarkerStrip));
    }

    [Test, Timeout(10_000)]
    public async Task ClampNumberAppliesMinimum(CancellationToken ct)
    {
        await AssertRewrittenAsync("""{"v":-5}""", """{"v":0}""", JsonRewriteOp.ClampNumber("v", minimum: 0));
    }

    [Test, Timeout(10_000)]
    public async Task ClampNumberAppliesMaximum(CancellationToken ct)
    {
        await AssertRewrittenAsync("""{"v":7.5}""", """{"v":2}""", JsonRewriteOp.ClampNumber("v", maximum: 2));
    }

    [Test, Timeout(10_000)]
    public async Task ClampNumberInRangeAndNonNumbersAreIdentity(CancellationToken ct)
    {
        await AssertIdentityAsync("""{"v":1.5}""", JsonRewriteOp.ClampNumber("v", minimum: 0, maximum: 2));
        await AssertIdentityAsync("""{"v":"x"}""", JsonRewriteOp.ClampNumber("v", minimum: 0, maximum: 2));
    }

    [Test, Timeout(10_000)]
    public async Task NoOpIdentityOnS1Request(CancellationToken ct)
    {
        string path = Path.Combine(FindRepoRoot(), "bench", "scenarios", "s1", "request.json");
        string json = File.ReadAllText(path);
        await AssertIdentityAsync(json, JsonRewriteOp.RemoveAtPath("not_present"));
    }

    [Test, Timeout(10_000)]
    public async Task NoOpIdentityOnAnS2Chunk(CancellationToken ct)
    {
        string path = Path.Combine(FindRepoRoot(), "bench", "scenarios", "s2", "response.sse");
        string line = File.ReadLines(path).First(static value => value.StartsWith("data: ", StringComparison.Ordinal));
        string json = line["data: ".Length..];
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        using var projection = new CopilotChatStreamProjection();
        await Assert.That(projection.TryProject(bytes, out ReadOnlyMemory<byte> result)).IsTrue();
        await Assert.That(result.Equals(bytes.AsMemory())).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task NoOpIdentityOnTextEscapesAndWhitespace(CancellationToken ct)
    {
        string json = "{ \"text\" : \"\\ud800 \\\" \\\\ caf\u00e9 \\u00e9\" }";
        await AssertIdentityAsync(json, JsonRewriteOp.RemoveAtPath("missing"));
    }

    [Test, Timeout(10_000)]
    public async Task LoneSurrogateKeyKeepsItsOriginalEscapeWhenSiblingChanges(CancellationToken ct)
    {
        JsonRewriteResult result = Apply("""{"q\uD800":"x\udc00","other":1}""", JsonRewriteOp.RemoveAtPath("other"));
        await Assert.That(Encoding.UTF8.GetString(result.Body.Span)).IsEqualTo("""{"q\uD800":"x\udc00"}""");
    }

    [Test, Timeout(10_000)]
    public async Task NumbersAreCopiedAsSentWhenTheDocumentChanges(CancellationToken ct)
    {
        JsonRewriteResult result = Apply(
            """{"model":"m","temperature":1.0,"top_p":-0,"seed":1e3,"x":1}""",
            JsonRewriteOp.SetAtPath("user", JsonRewriteValue.Text("u")),
            JsonRewriteOp.RemoveAtPath("x"));
        string actual = Encoding.UTF8.GetString(result.Body.Span);
        await Assert.That(actual.Contains("\"temperature\":1.0", StringComparison.Ordinal)).IsTrue();
        await Assert.That(actual.Contains("\"top_p\":-0", StringComparison.Ordinal)).IsTrue();
        await Assert.That(actual.Contains("\"seed\":1e3", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task HeaderSetAndRemoveMutateTheHeaderMapOnly(CancellationToken ct)
    {
        byte[] body = """{"a":1}"""u8.ToArray();
        var headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["old"] = "1", ["keep"] = "2" };
        using var buffer = new JsonRewriteBuffer(64);
        JsonRewriteResult result = JsonStreamRewriter.RewriteInto(
            body,
            [JsonRewriteOp.HeaderSet("new", "3"), JsonRewriteOp.HeaderRemove("old")],
            facts: null,
            headers,
            buffer);
        await Assert.That(result.BodyChanged).IsFalse();
        await Assert.That(result.Headers!["new"]).IsEqualTo("3");
        await Assert.That(result.Headers.ContainsKey("old")).IsFalse();
        await Assert.That(result.Headers["keep"]).IsEqualTo("2");
    }

    [Test, Timeout(10_000)]
    public async Task ParserRejectsDuplicateKeysOnlyWhenRequested(CancellationToken ct)
    {
        byte[] body = """{"a":1,"a":2}"""u8.ToArray();
        JsonRewriteParseResult strict = JsonRewriteParser.Parse(body, rejectDuplicateKeys: true);
        JsonRewriteParseResult loose = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);
        await Assert.That(strict.Success).IsFalse();
        await Assert.That(strict.Failure).IsEqualTo(JsonRewriteParseFailure.DuplicateKey);
        await Assert.That(loose.Success).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ParserRejectsInvalidUtf8AndMalformedInput(CancellationToken ct)
    {
        JsonRewriteParseResult utf8 = JsonRewriteParser.Parse(new byte[] { 0x7B, 0xFF, 0x7D }, rejectDuplicateKeys: false);
        JsonRewriteParseResult trailing = JsonRewriteParser.Parse("""{"a":1} x"""u8.ToArray(), rejectDuplicateKeys: false);
        JsonRewriteParseResult empty = JsonRewriteParser.Parse(ReadOnlyMemory<byte>.Empty, rejectDuplicateKeys: false);
        await Assert.That(utf8.Success).IsFalse();
        await Assert.That(utf8.Failure).IsEqualTo(JsonRewriteParseFailure.InvalidUtf8);
        await Assert.That(trailing.Success).IsFalse();
        await Assert.That(empty.Success).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BomIsStrippedForParsingAndRestoredWhenModified(CancellationToken ct)
    {
        byte[] body = [0xEF, 0xBB, 0xBF, .. "{\"a\":1}"u8];
        JsonRewriteResult changed = JsonStreamRewriter.Rewrite(body, [JsonRewriteOp.SetAtPath("b", JsonRewriteValue.Boolean(true))]);
        await Assert.That(changed.BodyChanged).IsTrue();
        await Assert.That(changed.Body.Span[..3].SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF })).IsTrue();
        await Assert.That(Encoding.UTF8.GetString(changed.Body.Span[3..])).IsEqualTo("""{"a":1,"b":true}""");

        JsonRewriteResult unchanged = JsonStreamRewriter.Rewrite(body, [JsonRewriteOp.RemoveAtPath("missing")]);
        await Assert.That(unchanged.BodyChanged).IsFalse();
        await Assert.That(unchanged.Body.Span.SequenceEqual(body)).IsTrue();
    }

    public static IEnumerable<int> DeepestFrameDepths() => [15, 16, 17, 32, 33, 64];

    [Test, MethodDataSource(nameof(DeepestFrameDepths)), Timeout(20_000)]
    public async Task StreamingRewriteMatchesDomAcrossObjectFrameDepthBoundaries(int deepestFrameDepth, CancellationToken ct)
    {
        int objects = deepestFrameDepth + 1;
        var json = new StringBuilder();
        for (int index = 0; index < objects; index++)
        {
            json.Append("""{"a":""");
        }

        json.Append('1');
        json.Append('}', objects);

        string path = string.Join('.', Enumerable.Repeat("a", objects));
        JsonRewriteOp[] ops = [JsonRewriteOp.SetAtPath(path, JsonRewriteValue.Text("leaf"))];
        (JsonDocument stream, JsonDocument dom) = ApplyStreamAndDom(json.ToString(), ops);
        using (stream)
        using (dom)
        {
            await Assert.That(FixtureJson.CanonicalEqual(dom.RootElement, stream.RootElement))
                .IsTrue()
                .Because($"depth {deepestFrameDepth}: dom {dom.RootElement.GetRawText()} stream {stream.RootElement.GetRawText()}");

            JsonElement leaf = stream.RootElement;
            for (int index = 0; index < objects; index++)
            {
                leaf = leaf.GetProperty("a");
            }

            await Assert.That(leaf.GetString()).IsEqualTo("leaf");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(20_000)]
    public async Task StreamingRewriteMatchesDomForDeepToolInputSchema(CancellationToken ct)
    {
        const int levels = 8;
        string json = """{"model":"m","tools":[{"name":"t","input_schema":"""
            + NestedObjectSchema(levels)
            + """}]}""";
        var path = new StringBuilder("tools[0].input_schema");
        for (int index = 0; index < levels; index++)
        {
            path.Append(".properties.child");
        }

        path.Append(".type");
        JsonRewriteOp[] ops = [JsonRewriteOp.SetAtPath(path.ToString(), JsonRewriteValue.Text("number"))];
        (JsonDocument stream, JsonDocument dom) = ApplyStreamAndDom(json, ops);
        using (stream)
        using (dom)
        {
            await Assert.That(FixtureJson.CanonicalEqual(dom.RootElement, stream.RootElement))
                .IsTrue()
                .Because($"dom {dom.RootElement.GetRawText()} stream {stream.RootElement.GetRawText()}");

            JsonElement leaf = stream.RootElement.GetProperty("tools")[0].GetProperty("input_schema");
            for (int index = 0; index < levels; index++)
            {
                leaf = leaf.GetProperty("properties").GetProperty("child");
            }

            await Assert.That(leaf.GetProperty("type").GetString()).IsEqualTo("number");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static string NestedObjectSchema(int levels)
    {
        var builder = new StringBuilder();
        for (int index = 0; index < levels; index++)
        {
            builder.Append("""{"type":"object","properties":{"child":""");
        }

        builder.Append("""{"type":"string"}""");
        builder.Append('}', levels * 2);
        return builder.ToString();
    }

    private static (JsonDocument Stream, JsonDocument Dom) ApplyStreamAndDom(string json, JsonRewriteOp[] ops)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        JsonRewriteResult streaming = JsonStreamRewriter.Rewrite(body, ops);
        JsonRewriteNode root = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false).Root!;
        JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(root, body, hadBom: false, ops);
        var options = new JsonDocumentOptions { MaxDepth = 256 };
        return (JsonDocument.Parse(streaming.Body, options),
            JsonDocument.Parse(dom.Body, options));
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ghcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
