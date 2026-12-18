using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

public sealed class ChatLegacyUpgradeTests
{
    private static async Task<(string Body, CopilotChatPatchPlan Plan)> ShapeAsync(string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(bytes, "application/json");
        await Assert.That(validation.Error is null).IsTrue().Because(validation.Error?.Message ?? "");
        OpenAiChatRequestFacts facts = validation.Facts!;
        CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(
            facts,
            new ModelResolutionResult(facts.Model, facts.Model, null),
            new CopilotRequestContext());
        using var buffer = new JsonRewriteBuffer(Math.Max(256, bytes.Length + 64));
        JsonRewriteResult result = JsonStreamRewriter.RewriteInto(bytes, plan.RequestOps, facts.GenericFacts, headers: null, buffer);
        if (result.BodyChanged)
        {
            await Assert.That(result.Body.Span.SequenceEqual(buffer.WrittenMemory.Span)).IsTrue()
                .Because("RewriteInto must write the rewritten body into the supplied buffer");
        }

        string body = Encoding.UTF8.GetString(result.Body.Span);
        return (body, plan);
    }

    private static async Task<OpenAiChatValidationResult> ValidateAsync(string json) =>
        await Task.FromResult(OpenAiChatRequestValidator.Validate(Encoding.UTF8.GetBytes(json), "application/json"));

    [Test, Timeout(10_000)]
    public async Task FunctionsAndFunctionCallAutoUpgradeToTools(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","parameters":{}}],"function_call":"auto"}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","parameters":{}},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":"auto"}""")).IsTrue().Because(body);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:functions")).IsTrue();
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:function_call")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FunctionsNoneUpgradesToToolChoiceNone(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f"}],"function_call":"none"}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f"},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":"none"}""")).IsTrue().Because(body);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NamedFunctionCallUpgradesToToolChoiceObject(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","description":"d","parameters":{"type":"object"}},{"name":"g"}],"function_call":{"name":"f"}}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","description":"d","parameters":{"type":"object"}}},{"type":"function","function":{"name":"g"},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""")).IsTrue().Because(body);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CurrentToolsWinsOverLegacyFunctions(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"legacy"}],"tools":[{"type":"function","function":{"name":"cur","parameters":{}}}],"function_call":"auto","tool_choice":"none"}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"cur","parameters":{}},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":"none"}""")).IsTrue().Because(body);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:functions")).IsTrue();
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:function_call")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CurrentToolChoiceWinsOverLegacyFunctionCall(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f"}],"function_call":{"name":"zz"},"tools":[{"type":"function","function":{"name":"cur","parameters":{}}}],"tool_choice":{"type":"function","function":{"name":"cur"}}}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"cur","parameters":{}},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":{"type":"function","function":{"name":"cur"}}}""")).IsTrue().Because(body);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:function_call")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AssistantFunctionCallAndFunctionMessagePairIntoCallFnId(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"function_call":{"name":"f","arguments":"{\"a\":1}"}},{"role":"function","name":"f","content":"result"}]}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"tool_calls":[{"id":"call_fn_1","type":"function","function":{"name":"f","arguments":"{\"a\":1}"}}]},{"role":"tool","tool_call_id":"call_fn_1","content":"result","copilot_cache_control":{"type":"ephemeral"}}]}""")).IsTrue().Because(body);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:messages[*].function_call")).IsTrue();
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:messages[*].role")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SynthesizedIdsDoNotReplaceOrDeduplicateClientIds(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"assistant","content":null,"tool_calls":[{"id":"call_fn_1","type":"function","function":{"name":"current","arguments":"{}"}}]},{"role":"assistant","content":null,"function_call":{"name":"legacy","arguments":"{}"}},{"role":"function","name":"legacy","content":"result"}]}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"assistant","content":null,"tool_calls":[{"id":"call_fn_1","type":"function","function":{"name":"current","arguments":"{}"}}]},{"role":"assistant","content":null,"tool_calls":[{"id":"call_fn_1","type":"function","function":{"name":"legacy","arguments":"{}"}}]},{"role":"tool","tool_call_id":"call_fn_1","content":"result","copilot_cache_control":{"type":"ephemeral"}}]}""")).IsTrue().Because(body);
    }

    [Test, Timeout(10_000)]
    public async Task ThreeFunctionCallPairsUseTheirAssistantTurnIndices(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"function_call":{"name":"f","arguments":"{}"}},{"role":"function","name":"f","content":"r1"},{"role":"user","content":"y"},{"role":"assistant","content":null,"function_call":{"name":"g","arguments":"{}"}},{"role":"function","name":"g","content":"r2"},{"role":"user","content":"z"},{"role":"assistant","content":null,"function_call":{"name":"h","arguments":"{}"}},{"role":"function","name":"h","content":"r3"}]}""");
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement messages = document.RootElement.GetProperty("messages");
        await Assert.That(messages[1].GetProperty("tool_calls")[0].GetProperty("id").GetString()).IsEqualTo("call_fn_1");
        await Assert.That(messages[2].GetProperty("tool_call_id").GetString()).IsEqualTo("call_fn_1");
        await Assert.That(messages[4].GetProperty("tool_calls")[0].GetProperty("id").GetString()).IsEqualTo("call_fn_4");
        await Assert.That(messages[5].GetProperty("tool_call_id").GetString()).IsEqualTo("call_fn_4");
        await Assert.That(messages[7].GetProperty("tool_calls")[0].GetProperty("id").GetString()).IsEqualTo("call_fn_7");
        await Assert.That(messages[8].GetProperty("tool_call_id").GetString()).IsEqualTo("call_fn_7");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnansweredAssistantFunctionCallIsStillUpgraded(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"function_call":{"name":"f","arguments":"{}"}}]}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"tool_calls":[{"id":"call_fn_1","type":"function","function":{"name":"f","arguments":"{}"}}],"copilot_cache_control":{"type":"ephemeral"}}]}""")).IsTrue().Because(body);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TwoPendingAssistantFunctionCallsPairLifo(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"function_call":{"name":"f","arguments":"{}"}},{"role":"assistant","content":null,"function_call":{"name":"g","arguments":"{}"}},{"role":"function","name":"g","content":"r2"}]}""");
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement messages = document.RootElement.GetProperty("messages");
        await Assert.That(messages[3].GetProperty("tool_call_id").GetString()).IsEqualTo("call_fn_2");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OrphanFunctionMessageIsRejectedWithTheCustomMessage(CancellationToken ct)
    {
        OpenAiChatValidationResult result = await ValidateAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"function","name":"f","content":"x"}]}""");
        await Assert.That(result.Error).IsNotNull();
        await Assert.That(result.Error!.HttpStatus).IsEqualTo(400);
        await Assert.That(result.Error.Param).IsEqualTo("openai.chat");
        ProxyErrorDetail detail = result.Error.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("custom");
        await Assert.That(detail.Message).IsEqualTo("function messages require a preceding assistant function_call");
        await Assert.That(detail.Path.Count).IsEqualTo(2);
        await Assert.That(detail.Path[0]).IsEqualTo("messages");
        await Assert.That(detail.Path[1]).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FunctionCallNamingAnUndeclaredFunctionIsRejected(CancellationToken ct)
    {
        OpenAiChatValidationResult result = await ValidateAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"function_call":{"name":"missing"}}""");
        await Assert.That(result.Error is not null).IsTrue();
        ProxyErrorDetail detail = result.Error!.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("custom");
        await Assert.That(detail.Message).IsEqualTo("function_call.name must reference a declared function");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FunctionCallReferencesToolsWhenToolsArePresentEvenIfFunctionsExist(CancellationToken ct)
    {
        OpenAiChatValidationResult result = await ValidateAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","parameters":{}}}],"functions":[{"name":"g"}],"function_call":{"name":"g"}}""");
        await Assert.That(result.Error is not null).IsTrue();
        await Assert.That(result.Error!.Details!.Single().Code).IsEqualTo("custom");

        OpenAiChatValidationResult ok = await ValidateAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","parameters":{}}}],"functions":[{"name":"g"}],"function_call":{"name":"f"}}""");
        await Assert.That(ok.Error is null).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ScannerAcceptsNamedToolChoiceReferencingUpgradedFunctions(CancellationToken ct)
    {
        const string json = """{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","parameters":{}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""";
        OpenAiChatRequestScanner.ScanStatus status = OpenAiChatRequestScanner.Scan(Encoding.UTF8.GetBytes(json), out OpenAiChatRequestFacts? facts);
        await Assert.That(status).IsEqualTo(OpenAiChatRequestScanner.ScanStatus.Valid);
        await Assert.That(facts!.FunctionsNonNull).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DetailedValidatorAcceptsNamedToolChoiceReferencingUpgradedFunctions(CancellationToken ct)
    {
        const string json = """{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","parameters":{}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""";
        OpenAiChatValidationResult detailed = OpenAiChatRequestValidator.ValidateDetailed(Encoding.UTF8.GetBytes(json));
        await Assert.That(detailed.Error is null).IsTrue().Because(detailed.Error?.Message ?? "");
        await Assert.That(detailed.Facts!.FunctionsNonNull).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NamedToolChoiceReferencesUpgradedFunctionsInShapedBody(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","parameters":{}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","parameters":{}},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""")).IsTrue().Because(body);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:functions")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NamedToolChoiceWithNullToolsStillUpgradesFunctions(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"tools":null,"functions":[{"name":"f","parameters":{}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","parameters":{}},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""")).IsTrue().Because(body);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NamedToolChoiceRejectsWhenToolsWinAndNameOnlyInFunctions(CancellationToken ct)
    {
        const string json = """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"cur","parameters":{}}}],"functions":[{"name":"legacy"}],"tool_choice":{"type":"function","function":{"name":"legacy"}}}""";
        OpenAiChatRequestScanner.ScanStatus status = OpenAiChatRequestScanner.Scan(Encoding.UTF8.GetBytes(json), out _);
        await Assert.That(status).IsEqualTo(OpenAiChatRequestScanner.ScanStatus.SchemaInvalid);
        OpenAiChatValidationResult result = await ValidateAsync(json);
        ProxyErrorDetail detail = result.Error!.Details!.Single();
        await Assert.That(detail.Code).IsEqualTo("custom");
        await Assert.That(detail.Message).IsEqualTo("tool_choice.function.name must reference a declared tool");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NamedToolChoiceRejectsWhenNoEffectiveDeclarationMatches(CancellationToken ct)
    {
        string[] inputs =
        [
            """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"cur","parameters":{}}}],"functions":[{"name":"legacy"}],"tool_choice":{"type":"function","function":{"name":"missing"}}}""",
            """{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"legacy"}],"tool_choice":{"type":"function","function":{"name":"missing"}}}""",
            """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[],"functions":[{"name":"legacy"}],"tool_choice":{"type":"function","function":{"name":"legacy"}}}""",
        ];
        foreach (string json in inputs)
        {
            OpenAiChatRequestScanner.ScanStatus status = OpenAiChatRequestScanner.Scan(Encoding.UTF8.GetBytes(json), out _);
            await Assert.That(status).IsEqualTo(OpenAiChatRequestScanner.ScanStatus.SchemaInvalid).Because(json);
            OpenAiChatValidationResult result = await ValidateAsync(json);
            ProxyErrorDetail detail = result.Error!.Details!.Single();
            await Assert.That(detail.Code).IsEqualTo("custom").Because(json);
            await Assert.That(detail.Message).IsEqualTo("tool_choice.function.name must reference a declared tool").Because(json);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullToolChoiceDoesNotSuppressFunctionCallUpgrade(CancellationToken ct)
    {
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","parameters":{}}],"tool_choice":null,"function_call":{"name":"f"}}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"f","parameters":{}},"copilot_cache_control":{"type":"ephemeral"}}],"tool_choice":{"type":"function","function":{"name":"f"}}}""")).IsTrue().Because(body);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FunctionCallReferenceIsIgnoredWhenToolChoiceIsPresent(CancellationToken ct)
    {
        OpenAiChatValidationResult result = await ValidateAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"cur","parameters":{}}}],"tool_choice":{"type":"function","function":{"name":"cur"}},"function_call":{"name":"zz"}}""");
        await Assert.That(result.Error is null).IsTrue();
        (string body, _) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"tools":[{"type":"function","function":{"name":"cur","parameters":{}}}],"tool_choice":{"type":"function","function":{"name":"cur"}},"function_call":{"name":"zz"}}""");
        await Assert.That(body.Contains("function_call", StringComparison.Ordinal)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ToolNormalizeDropsStrictAndExtrasOnUpgradedFunctions(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"}],"functions":[{"name":"f","description":"d","parameters":{"type":"object"},"strict":true,"extra":1}]}""");
        await Assert.That(body.Contains("strict", StringComparison.Ordinal)).IsFalse().Because(body);
        await Assert.That(body.Contains("extra", StringComparison.Ordinal)).IsFalse().Because(body);
        await Assert.That(body.Contains("\"description\":\"d\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(plan.Effects.Contains("lossy_field_ignored:functions[*].strict")).IsTrue();
        await Assert.That(plan.Effects.Contains("lossy_field_ignored:functions[*].extra")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonNullCurrentToolCallsWinsEvenWhenEmpty(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":"","tool_calls":[],"function_call":{"name":"f","arguments":"{}"}}]}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"}]}""")).IsTrue().Because(body);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:messages[*].function_call")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonEmptyCurrentToolCallsWinsOverFunctionCall(CancellationToken ct)
    {
        (string body, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"tool_calls":[{"id":"cur","type":"function","function":{"name":"g","arguments":"{}"}}],"function_call":{"name":"f","arguments":"{}"}}]}""");
        await Assert.That(FixtureJson.CanonicalEqual(body, """{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"tool_calls":[{"id":"cur","type":"function","function":{"name":"g","arguments":"{}"}}],"copilot_cache_control":{"type":"ephemeral"}}]}""")).IsTrue().Because(body);
        await Assert.That(plan.Effects.Contains("deprecated_field_upgraded:messages[*].function_call")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task WildcardEffectsAreRecordedOncePerPathNotPerElement(CancellationToken ct)
    {
        (_, CopilotChatPatchPlan plan) = await ShapeAsync("""{"model":"m","messages":[{"role":"user","content":"x"},{"role":"assistant","content":null,"function_call":{"name":"f","arguments":"{}"}},{"role":"function","name":"f","content":"a"},{"role":"assistant","content":null,"function_call":{"name":"g","arguments":"{}"}},{"role":"function","name":"g","content":"b"}]}""");
        await Assert.That(plan.Effects.Count(effect => effect == "deprecated_field_upgraded:messages[*].role")).IsEqualTo(1);
        await Assert.That(plan.Effects.Count(effect => effect == "deprecated_field_upgraded:messages[*].function_call")).IsEqualTo(1);
        await Assert.That(plan.Effects.Count(effect => effect == "deprecated_field_upgraded:functions")).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
