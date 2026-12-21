using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class ResponsesToolNormalizeTests
{
    [Test, Timeout(10_000)]
    public async Task AllThirteenAnnotationsRemovedRecursively(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":{"type":"object","$schema":"s","$id":"i","id":"j","title":"t","format":"f","default":1,"example":2,"examples":[3],"deprecated":true,"readOnly":true,"writeOnly":true,"contentEncoding":"utf-8","contentMediaType":"application/json","properties":{"a":{"type":"string","title":"drop","anyOf":[{"type":"string","default":"x"}],"items":{"type":"number","format":"int"}},"enum":{"type":"object","enum":[{"title":"keep"}]}},"required":["a"]}}]}
            """;
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement parameters = document.RootElement.GetProperty("tools")[0].GetProperty("parameters");
        await Assert.That(parameters.TryGetProperty("$schema", out _)).IsFalse();
        await Assert.That(parameters.TryGetProperty("title", out _)).IsFalse();
        JsonElement property = parameters.GetProperty("properties").GetProperty("a");
        await Assert.That(property.TryGetProperty("title", out _)).IsFalse();
        await Assert.That(property.GetProperty("anyOf")[0].TryGetProperty("default", out _)).IsFalse();
        await Assert.That(property.GetProperty("items").TryGetProperty("format", out _)).IsFalse();
        await Assert.That(parameters.GetProperty("required")[0].GetString()).IsEqualTo("a");
        await Assert.That(parameters.GetProperty("properties").GetProperty("enum").GetProperty("enum")[0].GetProperty("title").GetString()).IsEqualTo("keep");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PropertiesNamedTitleAndIdAreKeptWithInnerValuesStripped(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":{"type":"object","properties":{"title":{"type":"string","title":"inner","id":"inner-id"},"id":{"type":"string","format":"uuid"}},"required":["title","id"],"additionalProperties":false}}]}
            """;
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement properties = document.RootElement.GetProperty("tools")[0].GetProperty("parameters").GetProperty("properties");
        await Assert.That(properties.TryGetProperty("title", out JsonElement title)).IsTrue();
        await Assert.That(properties.TryGetProperty("id", out JsonElement id)).IsTrue();
        await Assert.That(title.TryGetProperty("title", out _)).IsFalse();
        await Assert.That(title.TryGetProperty("id", out _)).IsFalse();
        await Assert.That(id.TryGetProperty("format", out _)).IsFalse();
        await Assert.That(document.RootElement.GetProperty("tools")[0].GetProperty("parameters").GetProperty("additionalProperties").GetBoolean()).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ScopedContainersKeepMemberNamesAndDoNotDescendEnumConst(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":{"type":"object","title":"root","$defs":{"title":{"type":"string","title":"def"}},"definitions":{"id":{"type":"number","format":"int"}},"patternProperties":{"title":{"type":"string","default":"d"}},"dependentSchemas":{"id":{"type":"object","examples":["e"]}},"enum":[{"title":"kept"}],"const":{"default":"kept"},"properties":{"title":{"type":"string","title":"inner"}}}}]}
            """;
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement p = document.RootElement.GetProperty("tools")[0].GetProperty("parameters");
        await Assert.That(p.TryGetProperty("title", out _)).IsFalse();
        await Assert.That(p.GetProperty("$defs").TryGetProperty("title", out JsonElement defTitle)).IsTrue();
        await Assert.That(defTitle.TryGetProperty("title", out _)).IsFalse();
        await Assert.That(p.GetProperty("definitions").TryGetProperty("id", out JsonElement defId)).IsTrue();
        await Assert.That(defId.TryGetProperty("format", out _)).IsFalse();
        await Assert.That(p.GetProperty("patternProperties").TryGetProperty("title", out JsonElement pattern)).IsTrue();
        await Assert.That(pattern.TryGetProperty("default", out _)).IsFalse();
        await Assert.That(p.GetProperty("dependentSchemas").TryGetProperty("id", out JsonElement dependent)).IsTrue();
        await Assert.That(dependent.TryGetProperty("examples", out _)).IsFalse();
        await Assert.That(p.GetProperty("enum")[0].GetProperty("title").GetString()).IsEqualTo("kept");
        await Assert.That(p.GetProperty("const").GetProperty("default").GetString()).IsEqualTo("kept");
        await Assert.That(p.GetProperty("properties").GetProperty("title").TryGetProperty("title", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OtherKeysDescendAsSchemasAndArraysRecurse(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":{"type":"object","allOf":[{"type":"object","properties":{"x":{"type":"string","title":"drop"}}}],"if":{"type":"object","id":"drop"},"then":{"type":"object","format":"drop"},"not":{"type":"object","readOnly":true}}}]}
            """;
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement p = document.RootElement.GetProperty("tools")[0].GetProperty("parameters");
        await Assert.That(p.GetProperty("allOf")[0].GetProperty("properties").GetProperty("x").TryGetProperty("title", out _)).IsFalse();
        await Assert.That(p.GetProperty("if").TryGetProperty("id", out _)).IsFalse();
        await Assert.That(p.GetProperty("then").TryGetProperty("format", out _)).IsFalse();
        await Assert.That(p.GetProperty("not").TryGetProperty("readOnly", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StrictNullIsOmittedAndTrueFalseAbsentKept(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"a","parameters":{"type":"object"},"strict":null},{"type":"function","name":"b","parameters":{"type":"object"},"strict":true},{"type":"function","name":"c","parameters":{"type":"object"},"strict":false},{"type":"function","name":"d","parameters":{"type":"object"}}]}
            """;
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement tools = document.RootElement.GetProperty("tools");
        await Assert.That(tools[0].TryGetProperty("strict", out _)).IsFalse();
        await Assert.That(tools[1].GetProperty("strict").GetBoolean()).IsTrue();
        await Assert.That(tools[2].GetProperty("strict").GetBoolean()).IsFalse();
        await Assert.That(tools[3].TryGetProperty("strict", out _)).IsFalse();
        await Assert.That(result.Facts.FunctionSchemaNormalizedCount).IsEqualTo(1);
        await Assert.That(result.Plan.Effects.Contains("responses.function_schema_normalized:1")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ParametersNullStaysNullAndProducesNoOp(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":null}]}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("tools")[0].GetProperty("parameters").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(result.Plan.RequestOps.Any(static op => op.Kind == JsonRewriteOpKind.ReplaceSubtree)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyPatchShimOnReplacesCustomToolExactly(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"custom","name":"apply_patch","description":"old","format":{"type":"grammar","syntax":"lark","definition":"start: /.+/"}}]}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement tool = document.RootElement.GetProperty("tools")[0];
        await Assert.That(tool.GetRawText()).IsEqualTo("""{"type":"function","name":"apply_patch","description":"Use the `apply_patch` tool to edit files","parameters":{"type":"object","properties":{"input":{"type":"string","description":"The entire contents of the apply_patch command"}},"required":["input"]},"strict":false}""");
        await Assert.That(result.Facts.ApplyPatchCount).IsEqualTo(1);
        await Assert.That(result.Plan.Effects.Contains("responses.function_apply_patch:1")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyPatchShimOffLeavesCustomToolUntouched(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"custom","name":"apply_patch","description":"old","format":{"type":"text"}}]}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", false, null, ct);
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", false, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("tools")[0].GetProperty("type").GetString()).IsEqualTo("custom");
        await Assert.That(document.RootElement.GetProperty("tools")[0].GetProperty("description").GetString()).IsEqualTo("old");
        await Assert.That(result.Facts.ApplyPatchCount).IsEqualTo(0);
        await Assert.That(result.Plan.Effects.Any(static effect => effect.StartsWith("responses.function_apply_patch", StringComparison.Ordinal))).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OtherCustomAndBuiltInToolsPassUntouched(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"custom","name":"grammar","format":{"type":"grammar","syntax":"lark","definition":"start: /.+/"}},{"type":"web_search","search_context_size":"high"},{"type":"x_search","allowed_x_handles":["a"]},{"type":"web_search_preview"},{"type":"file_search"},{"type":"code_interpreter"},{"type":"image_generation"},{"type":"mcp","server_url":"https://x.test","server_label":"m"},{"type":"local_shell"},{"type":"shell"},{"type":"computer_use_preview"},{"type":"apply_patch"}]}
            """;
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument original = JsonDocument.Parse(body);
        using JsonDocument actual = JsonDocument.Parse(rewritten);
        await Assert.That(FixtureJson.CanonicalEqual(actual.RootElement.GetProperty("tools"), original.RootElement.GetProperty("tools"))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ApplyPatchToolChoiceStaysCustomWhileToolBecomesFunction(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"custom","name":"apply_patch"}],"tool_choice":{"type":"custom","name":"apply_patch"}}""";
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        await Assert.That(document.RootElement.GetProperty("tools")[0].GetProperty("type").GetString()).IsEqualTo("function");
        await Assert.That(document.RootElement.GetProperty("tool_choice").GetProperty("type").GetString()).IsEqualTo("custom");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MultipleToolsNormalizeInOrderAndCountEachEffectClass(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f1","parameters":{"type":"object","title":"drop"}},{"type":"custom","name":"apply_patch"},{"type":"function","name":"f2","parameters":{"type":"object"},"strict":null},{"type":"web_search"},{"type":"function","name":"f3","parameters":{"type":"object"}}]}
            """;
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        await Assert.That(result.Facts.ApplyPatchCount).IsEqualTo(1);
        await Assert.That(result.Facts.FunctionSchemaNormalizedCount).IsEqualTo(2);
        await Assert.That(result.Plan.Effects.Contains("responses.function_apply_patch:1")).IsTrue();
        await Assert.That(result.Plan.Effects.Contains("responses.function_schema_normalized:2")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnchangedFunctionToolAddsNoToolOp(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":{"type":"object","properties":{"x":{"type":"string"}}},"strict":true}]}""";
        ResponsesTestKit.PlanResult result = await ResponsesTestKit.CreatePlanAsync(body, "gpt-4.1", true, null, ct);
        await Assert.That(result.Plan.RequestOps.Any(static op => op.Kind == JsonRewriteOpKind.ReplaceSubtree)).IsFalse();
        await Assert.That(result.Plan.Effects.Any(static effect => effect.StartsWith("responses.function_schema_normalized", StringComparison.Ordinal))).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FunctionToolWithStrictTrueAndChangedParametersKeepsStrict(CancellationToken ct)
    {
        const string body = """{"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":{"type":"object","title":"drop"},"strict":true}]}""";
        string rewritten = await ResponsesTestKit.RewriteCreateAsync(body, "gpt-4.1", true, null, ct);
        using JsonDocument document = JsonDocument.Parse(rewritten);
        JsonElement tool = document.RootElement.GetProperty("tools")[0];
        await Assert.That(tool.GetProperty("strict").GetBoolean()).IsTrue();
        await Assert.That(tool.GetProperty("parameters").TryGetProperty("title", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ToolNormalizationOpCountIsConstantAndBothEnginesPreserveToolIndices(CancellationToken ct)
    {
        const int toolCount = 4_097;
        const string annotated = """{"type":"function","name":"annotated","parameters":{"type":"object","title":"drop"}}""";
        const string unchanged = """{"type" : "function", "name" : "unchanged", "strict" : true, "parameters" : {"type":"object"}}""";
        const string applyPatch = """{"type":"custom","name":"apply_patch"}""";
        const string nullStrict = """{"type":"function","name":"nullStrict","strict":null}""";
        static string Body(int count)
        {
            var builder = new StringBuilder("""{"model":"gpt-4.1","input":"hi","tools":[""");
            for (int index = 0; index < count; index++)
            {
                if (index > 0)
                {
                    builder.Append(',');
                }

                builder.Append((index % 4) switch
                {
                    0 => annotated,
                    1 => unchanged,
                    2 => applyPatch,
                    _ => nullStrict,
                });
            }

            return builder.Append("]}").ToString();
        }

        ResponsesTestKit.PlanResult small = await ResponsesTestKit.CreatePlanAsync(Body(4), "gpt-4.1", true, null, ct);
        ResponsesTestKit.PlanResult large = await ResponsesTestKit.CreatePlanAsync(Body(toolCount), "gpt-4.1", true, null, ct);
        await Assert.That(large.Plan.RequestOps.Count).IsEqualTo(small.Plan.RequestOps.Count);
        JsonRewriteOp[] replacements = large.Plan.RequestOps.Where(static op => op.Kind == JsonRewriteOpKind.ReplaceSubtree).ToArray();
        await Assert.That(replacements.Length).IsEqualTo(1);
        await Assert.That(replacements[0].Path.Text).IsEqualTo("tools[*]");

        using var buffer = new JsonRewriteBuffer(large.Facts.Body.Length);
        JsonRewriteResult streaming = JsonStreamRewriter.RewriteInto(
            large.Facts.Body, large.Plan.RequestOps, large.Facts.GenericFacts, headers: null, buffer);
        JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(
            large.Facts.Root, large.Facts.Body, large.Facts.HadBom, large.Plan.RequestOps, large.Facts.GenericFacts);
        foreach (ReadOnlyMemory<byte> output in new[] { streaming.Body, dom.Body })
        {
            using JsonDocument document = JsonDocument.Parse(output);
            JsonElement tools = document.RootElement.GetProperty("tools");
            await Assert.That(tools.GetArrayLength()).IsEqualTo(toolCount);
            await Assert.That(tools[0].GetProperty("parameters").TryGetProperty("title", out _)).IsFalse();
            await Assert.That(tools[1].GetRawText()).IsEqualTo(unchanged);
            await Assert.That(tools[toolCount - 4].GetRawText()).IsEqualTo(unchanged);
            await Assert.That(tools[toolCount - 3].GetProperty("type").GetString()).IsEqualTo("function");
            await Assert.That(tools[toolCount - 3].GetProperty("name").GetString()).IsEqualTo("apply_patch");
            await Assert.That(tools[toolCount - 2].TryGetProperty("strict", out _)).IsFalse();
            await Assert.That(tools[toolCount - 1].GetProperty("parameters").TryGetProperty("title", out _)).IsFalse();
        }
    }

    [Test, Timeout(10_000)]
    public async Task StreamingAndDomPathsProduceCanonicalEqualToolOutput(CancellationToken ct)
    {
        const string body = """
            {"model":"gpt-4.1","input":"hi","tools":[{"type":"function","name":"f","parameters":{"type":"object","title":"drop","properties":{"a":{"type":"string","format":"uuid"}}}}]}
            """;
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        OpenAiResponsesRequestFacts facts = OpenAiResponsesRequestValidator.Validate(bytes, "application/json", true).Facts!;
        ModelResolver resolver = await ResponsesTestKit.ResolverAsync(ResponsesTestKit.StandardCatalog, ct);
        ModelResolutionResult resolution = resolver.Resolve("gpt-4.1", ModelResolutionScope.Responses);
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(
            facts,
            resolution,
            new ModelProfile(resolution.Model),
            new CopilotRequestContext());
        using var buffer = new JsonRewriteBuffer(1024);
        JsonRewriteResult streaming = JsonStreamRewriter.RewriteInto(bytes, plan.RequestOps, facts.GenericFacts, headers: null, buffer);
        JsonRewriteResult dom = JsonStreamRewriter.RewriteDocument(facts.Root, bytes, facts.HadBom, plan.RequestOps, facts.GenericFacts);
        await Assert.That(FixtureJson.CanonicalEqual(
            JsonElement.Parse(Encoding.UTF8.GetString(streaming.Body.Span)),
            JsonElement.Parse(Encoding.UTF8.GetString(dom.Body.Span)))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
