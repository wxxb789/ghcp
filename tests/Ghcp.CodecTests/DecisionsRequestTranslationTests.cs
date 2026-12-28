using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotSystemOneWire;
using Ghcp.Features.Decisions;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DecisionsRequestTranslationTests
{
    private static DecisionRequest Request(string json) =>
        DecisionsRequestValidator.Validate(Encoding.UTF8.GetBytes(json), "application/json");

    private static DecisionRequestMap.TranslationResult Translate(string json)
    {
        DecisionRequest request = Request(json);
        DecisionRequestPolicy.AssertSupported(request);
        return DecisionRequestMap.Build(request, request.Model);
    }

    private static JsonDocument Upstream(string json) =>
        JsonDocument.Parse(Translate(json).UpstreamRequest);

    private static ProxyError PolicyError(string json)
    {
        try
        {
            _ = Translate(json);
        }
        catch (ProxyErrorException error)
        {
            return error.Error;
        }

        throw new InvalidOperationException("expected a translation policy error");
    }

    private static async Task AssertPolicyError(
        string json,
        string code,
        string message)
    {
        ProxyError error = PolicyError(json);
        await Assert.That(error.HttpStatus).IsEqualTo(400);
        await Assert.That(error.Kind).IsEqualTo(ProxyErrorKind.TranslationFailure);
        await Assert.That(error.Code).IsEqualTo(code);
        await Assert.That(error.Message).IsEqualTo(message);
    }

    private static string Predicate(string instructions) =>
        $$"""{"type":"predicate","instructions":{{instructions}}}""";

    private static string RequestWith(string question, string extra = "") =>
        $$"""{"model":"m","input":"x","questions":[{{question}}]{{extra}}}""";

    private static string RequestWithInput(string input, string extra = "") =>
        $$"""{"model":"m","input":{{input}},"questions":[{{Predicate("\"q\"")}}]{{extra}}}""";

    [Test]
    public async Task InstructionsStringPreserved(CancellationToken ct)
    {
        _ = ct;
        using JsonDocument upstream = Upstream(RequestWith(Predicate("\"keep this\"")));
        await Assert.That(upstream.RootElement.GetProperty("questions").GetProperty("q0")
            .GetProperty("instructions").GetString()).IsEqualTo("keep this");
    }

    [Test]
    public async Task InstructionPartsJoinWithBlankLine(CancellationToken ct)
    {
        _ = ct;
        string question = Predicate("""[{"type":"input_text","text":"a"},{"type":"input_text","text":"b"}]""");
        using JsonDocument upstream = Upstream(RequestWith(question));
        await Assert.That(upstream.RootElement.GetProperty("questions").GetProperty("q0")
            .GetProperty("instructions").GetString()).IsEqualTo("a\n\nb");
    }

    [Test]
    public async Task JsonInstructionPartsSerializedCompact(CancellationToken ct)
    {
        _ = ct;
        string question = Predicate(
            """[{"type":"input_text","text":"x"},{"type":"input_json","data":{"b":1,"a":[true,null]}}]""");
        using JsonDocument upstream = Upstream(RequestWith(question));
        await Assert.That(upstream.RootElement.GetProperty("questions").GetProperty("q0")
            .GetProperty("instructions").GetString()).IsEqualTo("x\n\n{\"b\":1,\"a\":[true,null]}");
    }

    [Test]
    public async Task StateAndMessagesTranslated(CancellationToken ct)
    {
        _ = ct;
        using (JsonDocument stringState = Upstream(RequestWithInput("\"hello\"")))
        {
            await Assert.That(stringState.RootElement.GetProperty("state").GetString()).IsEqualTo("hello");
        }

        const string messages =
            """[{"type":"message","role":"user","content":"hi"},{"role":"user","content":[{"type":"input_text","text":"t"},{"type":"input_json","data":{"k":1}}]},{"role":"assistant","content":[{"type":"output_text","text":"done"}]}]""";
        using JsonDocument translated = Upstream(RequestWithInput(messages));
        JsonElement state = translated.RootElement.GetProperty("state");
        await Assert.That(state.GetArrayLength()).IsEqualTo(3);
        await Assert.That(state[0].GetProperty("role").GetString()).IsEqualTo("user");
        await Assert.That(state[0].GetProperty("content").GetString()).IsEqualTo("hi");
        await Assert.That(state[1].GetProperty("content")[0].GetProperty("type").GetString()).IsEqualTo("input_text");
        await Assert.That(state[1].GetProperty("content")[1].GetProperty("data").GetProperty("k").GetInt32())
            .IsEqualTo(1);
        await Assert.That(state[2].GetProperty("content")[0].GetProperty("type").GetString())
            .IsEqualTo("output_text");
        await Assert.That(state[2].GetProperty("content")[0].GetProperty("text").GetString())
            .IsEqualTo("done");
    }

    [Test]
    public async Task QuestionKeysFollowPublicIndex(CancellationToken ct)
    {
        _ = ct;
        string json =
            $$"""{"model":"m","input":"x","questions":[{{Predicate("\"a\"")}},{{Predicate("\"b\"")}},{{Predicate("\"c\"")}}]}""";
        DecisionRequestMap.TranslationResult result = Translate(json);
        await Assert.That(result.Questions.Select(static q => q.Key).SequenceEqual(["q0", "q1", "q2"])).IsTrue();
        using JsonDocument upstream = JsonDocument.Parse(result.UpstreamRequest);
        string[] keys = upstream.RootElement.GetProperty("questions").EnumerateObject()
            .Select(static property => property.Name).ToArray();
        await Assert.That(keys.SequenceEqual(["q0", "q1", "q2"])).IsTrue();
    }

    [Test]
    public async Task PredicateMapsToNoul(CancellationToken ct)
    {
        _ = ct;
        string question = """{"type":"predicate","name":"is_safe","instructions":"safe?"}""";
        using JsonDocument upstream = Upstream(RequestWith(question));
        JsonElement mapped = upstream.RootElement.GetProperty("questions").GetProperty("q0");
        await Assert.That(mapped.GetProperty("type").GetString()).IsEqualTo("noul");
        await Assert.That(mapped.GetProperty("instructions").GetString()).IsEqualTo("safe?");
        await Assert.That(mapped.TryGetProperty("name", out _)).IsFalse();
    }

    [Test]
    public async Task ChoiceCriteriaQuotesStringsAndKeepsBooleans(CancellationToken ct)
    {
        _ = ct;
        string question =
            """{"type":"choice","instructions":"pick","choices":[{"value":"a"},{"value":false}]}""";
        DecisionRequestMap.TranslationResult result = Translate(RequestWith(question));
        using JsonDocument upstream = JsonDocument.Parse(result.UpstreamRequest);
        JsonElement criteria = upstream.RootElement.GetProperty("questions").GetProperty("q0").GetProperty("criteria");
        await Assert.That(criteria.GetProperty("c0").GetString()).IsEqualTo("\"a\"");
        await Assert.That(criteria.GetProperty("c1").GetString()).IsEqualTo("false");
        await Assert.That(result.Questions[0].ChoiceValues[0].StringValue).IsEqualTo("a");
        await Assert.That(result.Questions[0].ChoiceValues[1].IsBoolean).IsTrue();
        await Assert.That(result.Questions[0].ChoiceValues[1].BooleanValue).IsFalse();
    }

    [Test]
    public async Task ChoiceCriteriaAppendsDescription(CancellationToken ct)
    {
        _ = ct;
        string question =
            """{"type":"choice","instructions":"pick","choices":[{"value":"a","description":"first"},{"value":true}]}""";
        using JsonDocument upstream = Upstream(RequestWith(question));
        JsonElement criteria = upstream.RootElement.GetProperty("questions").GetProperty("q0").GetProperty("criteria");
        await Assert.That(criteria.GetProperty("c0").GetString()).IsEqualTo("\"a\": first");
        await Assert.That(criteria.GetProperty("c1").GetString()).IsEqualTo("true");
    }

    [Test]
    public async Task ChoiceKeysSyntheticAndOrdered(CancellationToken ct)
    {
        _ = ct;
        string question =
            """{"type":"choice","instructions":"pick","choices":[{"value":"__proto__"},{"value":"z"}]}""";
        DecisionRequestMap.TranslationResult result = Translate(RequestWith(question));
        await Assert.That(result.Questions[0].ChoiceValues.Select(static c => c.Key).SequenceEqual(["c0", "c1"]))
            .IsTrue();
        using JsonDocument upstream = JsonDocument.Parse(result.UpstreamRequest);
        string[] keys = upstream.RootElement.GetProperty("questions").GetProperty("q0").GetProperty("criteria")
            .EnumerateObject().Select(static property => property.Name).ToArray();
        await Assert.That(keys.SequenceEqual(["c0", "c1"])).IsTrue();
        await Assert.That(result.Questions[0].ChoiceValues[0].StringValue).IsEqualTo("__proto__");
    }

    [Test]
    public async Task ScoreCriteriaAndLabelsMapping(CancellationToken ct)
    {
        _ = ct;
        string question =
            """{"type":"score","instructions":"rate","levels":[{"label":"low","description":"bad"},{"label":"high"}]}""";
        DecisionRequestMap.TranslationResult result = Translate(RequestWith(question));
        using JsonDocument upstream = JsonDocument.Parse(result.UpstreamRequest);
        JsonElement criteria = upstream.RootElement.GetProperty("questions").GetProperty("q0").GetProperty("criteria");
        await Assert.That(criteria.GetArrayLength()).IsEqualTo(2);
        await Assert.That(criteria[0].GetString()).IsEqualTo("low: bad");
        await Assert.That(criteria[1].GetString()).IsEqualTo("high");
        await Assert.That(result.Questions[0].ScoreLabels.SequenceEqual(["low", "high"])).IsTrue();
    }

    [Test]
    public async Task DuplicateChoiceValuesRejected(CancellationToken ct)
    {
        _ = ct;
        string question =
            """{"type":"choice","instructions":"pick","choices":[{"value":"a"},{"value":"a"}]}""";
        await AssertPolicyError(
            RequestWith(question),
            "invalid_decisions_choice",
            "Duplicate choice values are not supported.");
    }

    [Test]
    public async Task ImageEvidenceRejected(CancellationToken ct)
    {
        _ = ct;
        const string input =
            """[{"type":"message","role":"user","content":[{"type":"input_image","image_url":"https://example.test/a.png"}]}]""";
        await AssertPolicyError(
            RequestWithInput(input),
            "unsupported_decisions_image",
            "Image input is not supported by System One models.");
    }

    [Test]
    public async Task AssistantRefusalAndAssistantContentRejected(CancellationToken ct)
    {
        _ = ct;
        const string refusal =
            """[{"role":"assistant","content":[{"type":"refusal","refusal":"no"}]}]""";
        await AssertPolicyError(
            RequestWithInput(refusal),
            "unsupported_decisions_assistant_refusal",
            "Assistant refusal evidence is not supported by System One models.");
        const string text =
            """[{"role":"assistant","content":[{"type":"input_text","text":"x"}]}]""";
        await AssertPolicyError(
            RequestWithInput(text),
            "unsupported_decisions_assistant_content",
            "Assistant messages support only output_text content for System One models.");
    }

    [Test]
    public async Task RolePhaseAndJsonPolicyRejected(CancellationToken ct)
    {
        _ = ct;
        const string phase =
            """[{"type":"message","role":"assistant","content":"x","phase":"final_answer"}]""";
        await AssertPolicyError(
            RequestWithInput(phase),
            "unsupported_decisions_message_phase",
            "Message phase is not supported by System One models.");
        const string json =
            """[{"type":"message","role":"developer","content":[{"type":"input_json","data":{"a":1}}]}]""";
        await AssertPolicyError(
            RequestWithInput(json),
            "unsupported_decisions_json_role",
            "JSON input parts are supported only on user messages.");
        const string output =
            """[{"type":"message","role":"user","content":[{"type":"output_text","text":"x"}]}]""";
        await AssertPolicyError(
            RequestWithInput(output),
            "unsupported_decisions_message_content",
            "Output text and refusal parts are supported only on assistant messages.");
    }

    [Test]
    public async Task ToolItemAndQuestionLimitRejected(CancellationToken ct)
    {
        _ = ct;
        const string tool =
            """[{"type":"function_call","arguments":"{}","call_id":"c1","name":"fn"}]""";
        await AssertPolicyError(
            RequestWithInput(tool),
            "unsupported_decisions_tool_item",
            "Tool-call and tool-output evidence is not supported by System One models.");
        var questions = new StringBuilder();
        for (int index = 0; index < 256; index++)
        {
            if (index > 0)
            {
                questions.Append(',');
            }

            questions.Append(Predicate("\"q\""));
        }

        await AssertPolicyError(
            $$"""{"model":"m","input":"x","questions":[{{questions}}]}""",
            "unsupported_decisions_question_count",
            "System One models accept at most 255 questions.");
    }

    [Test]
    public async Task UnsupportedTopLevelSafetyCacheRejected(CancellationToken ct)
    {
        _ = ct;
        string baseRequest = RequestWith(Predicate("\"q\""));
        await AssertPolicyError(
            baseRequest[..^1] + ""","safety_identifier":"s"}""",
            "unsupported_decisions_safety_identifier",
            "safety_identifier is not supported by System One models.");
        await AssertPolicyError(
            baseRequest[..^1] + ""","prompt_cache_key":"k"}""",
            "unsupported_decisions_prompt_cache_key",
            "prompt_cache_key is not supported by System One models.");
        await AssertPolicyError(
            baseRequest[..^1] + ""","prompt_cache_options":{"mode":"explicit"}}""",
            "unsupported_decisions_prompt_cache_options",
            "prompt_cache_options is not supported by System One models.");
    }
}
