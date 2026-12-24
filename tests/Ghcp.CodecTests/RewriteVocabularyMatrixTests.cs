using System.Buffers;
using System.Collections;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

/// <summary>
/// Every member of the closed rewrite vocabulary at object-frame depth boundaries, in four container
/// shapes, executed by both the streaming rewriter and the DOM rewriter: canonically equal bodies, an
/// observable effect (or a throw on both sides), and the wrapper depth each case was built for.
/// </summary>
public sealed class RewriteVocabularyMatrixTests
{
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 1024 };

    public static IEnumerable<int> Depths() => [15, 16, 17, 31, 32, 33, 63, 64, 65];

    public static IEnumerable<string> ShapeNames() =>
        ["objects", "arrays-of-arrays", "alternating-object-first", "alternating-array-first"];

    public static IEnumerable<string> MemberNames()
    {
        foreach (JsonRewriteOpKind kind in Enum.GetValues<JsonRewriteOpKind>())
        {
            yield return nameof(JsonRewriteOpKind) + "." + kind;
        }

        foreach (JsonPatchPredicate predicate in Enum.GetValues<JsonPatchPredicate>())
        {
            yield return nameof(JsonPatchPredicate) + "." + predicate;
        }

        foreach (JsonSubtreeProducer producer in Enum.GetValues<JsonSubtreeProducer>())
        {
            yield return nameof(JsonSubtreeProducer) + "." + producer;
        }

        foreach (JsonStringTransform transform in Enum.GetValues<JsonStringTransform>())
        {
            yield return nameof(JsonStringTransform) + "." + transform;
        }
    }

    public static IEnumerable<(int Depth, string Shape, string Member)> Cases()
    {
        foreach (int depth in Depths())
        {
            foreach (string shape in ShapeNames())
            {
                foreach (string member in MemberNames())
                {
                    yield return (depth, shape, member);
                }
            }
        }
    }

    [Test, MethodDataSource(nameof(Cases)), Timeout(10_000)]
    public async Task Matrix(int depth, string shape, string member, CancellationToken ct)
    {
        VocabularyFrame.Frame frame = VocabularyFrame.Build(shape, depth);
        await Assert.That(VocabularyFrame.MaxDepth(frame.Text))
            .IsEqualTo(depth)
            .Because($"{shape} at depth {depth} must nest exactly that many containers before leaf context");

        CaseSpec spec = BuildCase(frame.Path, member);
        int placeholder = frame.Text.LastIndexOf('0');
        string document = frame.Text[..placeholder] + spec.LeafJson + frame.Text[(placeholder + 1)..];

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["x-r"] = "1" };
        JsonRewriteOp[] ops = [spec.Op];
        RequestFacts? facts = spec.Facts;

        JsonRewriteResult? stream = null;
        bool streamThrew = false;
        try
        {
            stream = JsonStreamRewriter.Rewrite(Encoding.UTF8.GetBytes(document), ops, facts, headers);
        }
        catch (NotSupportedException)
        {
            streamThrew = true;
        }

        JsonRewriteResult? dom = null;
        bool domThrew = false;
        try
        {
            JsonRewriteNode root = JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(document), rejectDuplicateKeys: false).Root!;
            dom = JsonStreamRewriter.RewriteDocument(root, Encoding.UTF8.GetBytes(document), hadBom: false, ops, facts, headers);
        }
        catch (NotSupportedException)
        {
            domThrew = true;
        }

        string label = $"{shape} depth {depth} {member}";
        if (spec.ExpectThrow)
        {
            await Assert.That(streamThrew).IsTrue().Because(label);
            await Assert.That(domThrew).IsTrue().Because(label);
            await Assert.That(ct.IsCancellationRequested).IsFalse();
            return;
        }

        await Assert.That(streamThrew).IsFalse().Because($"stream threw for {label}");
        await Assert.That(domThrew).IsFalse().Because($"dom threw for {label}");

        using JsonDocument streamBody = JsonDocument.Parse(stream!.Body, DocumentOptions);
        using JsonDocument domBody = JsonDocument.Parse(dom!.Body, DocumentOptions);
        await Assert.That(FixtureJson.CanonicalEqual(streamBody.RootElement, domBody.RootElement))
            .IsTrue()
            .Because($"{label}: stream {Encoding.UTF8.GetString(stream.Body.Span)} dom {Encoding.UTF8.GetString(dom.Body.Span)}");

        bool streamEffect = stream.BodyChanged || !HeadersEqual(headers, stream.Headers);
        bool domEffect = dom.BodyChanged || !HeadersEqual(headers, dom.Headers);
        await Assert.That(streamEffect).IsTrue().Because($"{label} had no stream effect");
        await Assert.That(domEffect).IsTrue().Because($"{label} had no dom effect");

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static bool HeadersEqual(Dictionary<string, string> input, IReadOnlyDictionary<string, string>? output)
    {
        if (output is null || output.Count != input.Count)
        {
            return false;
        }

        foreach ((string key, string value) in input)
        {
            if (!output.TryGetValue(key, out string? actual) || !string.Equals(actual, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record CaseSpec(string LeafJson, JsonRewriteOp Op, RequestFacts? Facts, bool ExpectThrow);

    private const string MarkerString = "\"keep __SUBAGENT_MARKER__{\\\"agent_id\\\":\\\"a\\\"}\"";

    private static string Child(string path, string name) => path.Length == 0 ? name : path + "." + name;

    private static CaseSpec BuildCase(string path, string member)
    {
        string prefix = member[..member.IndexOf('.')];
        string name = member[(member.IndexOf('.') + 1)..];
        switch (prefix)
        {
            case nameof(JsonRewriteOpKind):
                return BuildOp(path, name);
            case nameof(JsonPatchPredicate):
                return BuildPredicate(path, Enum.Parse<JsonPatchPredicate>(name));
            case nameof(JsonSubtreeProducer):
                return BuildProducer(path, Enum.Parse<JsonSubtreeProducer>(name));
            default:
                return Enum.Parse<JsonStringTransform>(name) switch
                {
                    JsonStringTransform.None => new CaseSpec("0", JsonRewriteOp.RewriteString(path, JsonStringTransform.None), null, ExpectThrow: true),
                    JsonStringTransform.SubagentMarkerStrip => new CaseSpec(
                        MarkerString,
                        JsonRewriteOp.RewriteString(path, JsonStringTransform.SubagentMarkerStrip),
                        null,
                        ExpectThrow: false),
                    var transform => throw new InvalidDataException($"unknown transform {transform}"),
                };
        }
    }

    private static CaseSpec BuildOp(string path, string name) =>
        Enum.Parse<JsonRewriteOpKind>(name) switch
        {
            JsonRewriteOpKind.SetAtPath => new CaseSpec(
                """{"k":1}""",
                JsonRewriteOp.SetAtPath(Child(path, "k"), JsonRewriteValue.Text("v")),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.RemoveAtPath => new CaseSpec(
                """{"k":1}""",
                JsonRewriteOp.RemoveAtPath(Child(path, "k")),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.RenameKey => new CaseSpec(
                """{"k":1}""",
                JsonRewriteOp.RenameKey(Child(path, "k"), "r"),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.ProjectObject => new CaseSpec(
                """{"k":1,"j":2}""",
                JsonRewriteOp.ProjectObject(path, ["k"]),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.RemoveArrayElementsWhere => new CaseSpec(
                "[1,2]",
                JsonRewriteOp.RemoveArrayElementsWhere(path, JsonPatchPredicate.None),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.ReplaceSubtree => new CaseSpec(
                "\"stop\"",
                JsonRewriteOp.ReplaceSubtree(path, JsonSubtreeProducer.ChatStopToArray),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.RewriteString => new CaseSpec(
                MarkerString,
                JsonRewriteOp.RewriteString(path, JsonStringTransform.SubagentMarkerStrip),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.ClampNumber => new CaseSpec(
                "9",
                JsonRewriteOp.ClampNumber(path, minimum: 0, maximum: 3),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.HeaderSet => new CaseSpec(
                "0",
                JsonRewriteOp.HeaderSet("x-m", "1"),
                null,
                ExpectThrow: false),
            JsonRewriteOpKind.HeaderRemove => new CaseSpec(
                "0",
                JsonRewriteOp.HeaderRemove("x-r"),
                null,
                ExpectThrow: false),
            var kind => throw new InvalidDataException($"unknown op kind {kind}"),
        };

    private static CaseSpec BuildPredicate(string path, JsonPatchPredicate predicate) =>
        predicate switch
        {
            JsonPatchPredicate.None => ArrayCase(path, "[1,2]", predicate),
            JsonPatchPredicate.Null => ArrayCase(path, "[null,1]", predicate),
            JsonPatchPredicate.Falsy => ArrayCase(path, "[0,1]", predicate),
            JsonPatchPredicate.ChatDeltaRoleDropped => ArrayCase(path, """["developer","x"]""", predicate),
            JsonPatchPredicate.MessagesPlaceholderThinking => ArrayCase(
                path,
                """[{"type":"thinking"},{"type":"text","text":"x"}]""",
                predicate),
            JsonPatchPredicate.ResponsesUnresolvableItem => ArrayCase(
                path,
                """[{"type":"item_reference"},{"type":"message"}]""",
                predicate),
            JsonPatchPredicate.SubagentMarkerEmptied => new CaseSpec(
                """{"messages":[{"role":"user","content":""},{"role":"user","content":"x"}]}""",
                JsonRewriteOp.RemoveArrayElementsWhere(Child(path, "messages"), predicate),
                null,
                ExpectThrow: false),
            JsonPatchPredicate.CurrentSpellingPresent => new CaseSpec(
                """{"max_tokens":1,"max_completion_tokens":2}""",
                JsonRewriteOp.RemoveAtPath(Child(path, "max_tokens"), predicate),
                null,
                ExpectThrow: false),
            JsonPatchPredicate.ChatEmptyToolCalls => new CaseSpec(
                """{"tool_calls":[]}""",
                JsonRewriteOp.RemoveAtPath(Child(path, "tool_calls"), predicate),
                null,
                ExpectThrow: false),
            JsonPatchPredicate.ResponsesMessagePhase => new CaseSpec(
                """{"type":"message","phase":"final"}""",
                JsonRewriteOp.RemoveAtPath(Child(path, "phase"), predicate),
                null,
                ExpectThrow: false),
            JsonPatchPredicate.MessagesCacheControlExtraKeys => new CaseSpec(
                """{"type":"text","cache_control":{"type":"ephemeral"}}""",
                JsonRewriteOp.ProjectObject(path, ["type"], predicate),
                null,
                ExpectThrow: false),
            JsonPatchPredicate.ResponsesMarkerString => new CaseSpec(
                MarkerString,
                JsonRewriteOp.RewriteString(path, JsonStringTransform.SubagentMarkerStrip, predicate),
                FactsMarking(path, predicate),
                ExpectThrow: false),
            JsonPatchPredicate.ResponsesToolNeedsNormalization => new CaseSpec(
                """{"input":[{"type":"function","parameters":{"type":"object","$schema":"https://example.test/schema"}}]}""",
                JsonRewriteOp.ReplaceSubtree(
                    Child(path, "input[0]"),
                    JsonSubtreeProducer.ResponsesToolNormalize,
                    predicate),
                ToolNormalizationFacts(),
                ExpectThrow: false),
            JsonPatchPredicate.ResponsesBeforeLatestCompaction or JsonPatchPredicate.MessagesUserTextCitations =>
                ArrayCase(path, "[1,2]", predicate, expectThrow: true),
            var other => throw new InvalidDataException($"unknown predicate {other}"),
        };

    private static CaseSpec ArrayCase(string path, string leaf, JsonPatchPredicate predicate, bool expectThrow = false) =>
        new(leaf, JsonRewriteOp.RemoveArrayElementsWhere(path, predicate), null, expectThrow);

    private static CaseSpec BuildProducer(string path, JsonSubtreeProducer producer)
    {
        switch (producer)
        {
            case JsonSubtreeProducer.None:
                // ReplaceSubtree has no None implementation on either executor: both throw.
                return new CaseSpec("0", JsonRewriteOp.ReplaceSubtree(path, producer), null, ExpectThrow: true);
            case JsonSubtreeProducer.ChatMessageContentNormalize:
                return Produced(path, """[{"type":"text","text":"x"},{"type":"text","text":""}]""", producer);
            case JsonSubtreeProducer.ChatStopToArray:
                return Produced(path, "\"end\"", producer);
            case JsonSubtreeProducer.ChatToolChoiceNormalize:
                return Produced(path, "\"bogus\"", producer);
            case JsonSubtreeProducer.ChatToolNormalize:
                return Produced(path, """{"type":"function","function":{"name":"f"}}""", producer);
            case JsonSubtreeProducer.ChatLegacyFunctionsToTools:
                return Produced(path, """[{"name":"f","parameters":{"type":"object"}}]""", producer);
            case JsonSubtreeProducer.ChatLegacyFunctionCallToToolChoice:
                return Produced(path, """{"name":"f"}""", producer);
            case JsonSubtreeProducer.ChatLegacyFunctionMessage:
                {
                    // The producer reads the legacy call id and kind the scan recorded for that path.
                    var facts = new RequestFacts();
                    string concrete = JsonPath.Format(JsonPath.Parse(path).Segments);
                    facts.SetValue(concrete, "call_id", "call_1");
                    facts.SetValue(concrete, "legacy_kind", "function");
                    return new CaseSpec(
                        """{"role":"function","name":"f","content":"x"}""",
                        JsonRewriteOp.ReplaceSubtree(path, producer),
                        facts,
                        ExpectThrow: false);
                }
            case JsonSubtreeProducer.MessagesOutputFormatToOutputConfig:
                {
                    var facts = new RequestFacts();
                    // The streaming executor reads the parent's legacy key from the scan facts, not the tree.
                    facts.SetValue(string.Empty, "messages.output_config_present", "true");
                    facts.SetValue(string.Empty, "messages.output_format", """{"type":"json_schema"}""");
                    return new CaseSpec(
                        """{"output_config":{}}""",
                        JsonRewriteOp.ReplaceSubtree(Child(path, "output_config"), producer),
                        facts,
                        ExpectThrow: false);
                }

            case JsonSubtreeProducer.MessagesThinkingToAdaptive:
                return Produced(path, """{"type":"enabled","budget_tokens":1024}""", producer);
            case JsonSubtreeProducer.MessagesSearchResultFlatten:
                return new CaseSpec(
                    """{"type":"tool_result","content":[{"type":"search_result"},{"type":"text","text":"x"}]}""",
                    JsonRewriteOp.ReplaceSubtree(Child(path, "content"), producer),
                    null,
                    ExpectThrow: false);
            case JsonSubtreeProducer.ResponsesToolNormalize:
                return Produced(
                    path,
                    """{"type":"function","parameters":{"type":"object","$schema":"https://example.test/schema"}}""",
                    producer);
            default:
                throw new InvalidDataException($"unknown producer {producer}");
        }
    }

    private static CaseSpec Produced(string path, string leaf, JsonSubtreeProducer producer) =>
        new(leaf, JsonRewriteOp.ReplaceSubtree(path, producer), null, ExpectThrow: false);

    private static RequestFacts FactsMarking(string path, JsonPatchPredicate predicate)
    {
        var facts = new RequestFacts();
        facts.MarkPath(JsonPath.Format(JsonPath.Parse(path).Segments), predicate);
        return facts;
    }

    private static RequestFacts ToolNormalizationFacts() =>
        new() { ResponsesToolNormalization = new BitArray(1, true) };
}
