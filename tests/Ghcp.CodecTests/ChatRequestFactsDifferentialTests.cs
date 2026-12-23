using System.Globalization;
using System.Text;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.CodecTests;

public sealed class ChatRequestFactsDifferentialTests
{
    [Test, Timeout(10_000)]
    public async Task RequestFixturesAgreeBetweenFastAndFallbackPaths(CancellationToken ct)
    {
        string directory = FixtureJson.FixtureDirectory("CopilotChatWire");
        int cases = 0;
        foreach (string path in Directory.GetFiles(directory, "*.in.json").OrderBy(static value => value, StringComparer.Ordinal))
        {
            byte[] body = await File.ReadAllBytesAsync(path, ct);
            await AssertCaseAgreementAsync(Path.GetFileName(path), body);
            cases++;
        }

        await Assert.That(cases).IsGreaterThanOrEqualTo(111);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GeneratedCorpusAgreesBetweenFastFallbackAndDetailed(CancellationToken ct)
    {
        int cases = 0;
        int accepted = 0;
        int rejected = 0;
        foreach (string json in GeneratedCorpus())
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            OpenAiChatValidationResult detailed = OpenAiChatRequestValidator.ValidateDetailed(body);
            if (detailed.Error is null)
            {
                accepted++;
            }
            else
            {
                rejected++;
            }

            await AssertCaseAgreementAsync($"generated-{cases}: {json}", body);
            cases++;
        }

        await Assert.That(cases).IsGreaterThanOrEqualTo(700);
        await Assert.That(accepted).IsGreaterThan(400);
        await Assert.That(rejected).IsGreaterThan(50);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task StreamingImagePartWithNullTextIsAcceptedAndFactsEqual(CancellationToken ct)
    {
        const string json = """{"model":"m","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"http://x"},"text":null}]}],"stream":true}""";
        await AssertCaseAgreementAsync("image-part-null-text", Encoding.UTF8.GetBytes(json));
        OpenAiChatValidationResult detailed = OpenAiChatRequestValidator.ValidateDetailed(Encoding.UTF8.GetBytes(json));
        await Assert.That(detailed.Error is null).IsTrue();
        await Assert.That(detailed.Facts!.StreamTrue).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task AssertCaseAgreementAsync(string name, byte[] body)
    {
        OpenAiChatRequestScanner.ScanStatus status = OpenAiChatRequestScanner.Scan(body, out OpenAiChatRequestFacts? fastFacts);
        OpenAiChatValidationResult detailed = OpenAiChatRequestValidator.ValidateDetailed(body);
        OpenAiChatValidationResult full = OpenAiChatRequestValidator.Validate(body, "application/json");
        bool fastAccepted = status == OpenAiChatRequestScanner.ScanStatus.Valid;
        bool detailedAccepted = detailed.Error is null;

        await Assert.That(fastAccepted).IsEqualTo(detailedAccepted)
            .Because($"{name}: fast scanner {status}, detailed {detailed.Error?.Message ?? "accepted"}");
        await Assert.That(full.Error is null).IsEqualTo(detailedAccepted)
            .Because($"{name}: Validate disagreed with detailed validation");
        if (!fastAccepted || !detailedAccepted)
        {
            return;
        }

        string fastSignature = FactsSignature(fastFacts!);
        string fallbackSignature = FactsSignature(detailed.Facts!);
        await Assert.That(fallbackSignature).IsEqualTo(fastSignature).Because(name);
    }

    private static string FactsSignature(OpenAiChatRequestFacts facts)
    {
        var builder = new StringBuilder();
        builder.Append("body=").Append(Convert.ToHexString(facts.Body.Span)).Append('\n');
        builder.Append("model=").Append(facts.Model).Append('\n');
        builder.Append("hasMarker=").Append(facts.HasMarker).Append('\n');
        if (facts.Marker is { } marker)
        {
            builder.Append("marker=")
                .Append(marker.AgentId.IsPresent).Append(',').Append(marker.AgentId.IsTruthy).Append(',').Append(marker.AgentId.Text)
                .Append('|').Append(marker.SessionId.IsPresent).Append(',').Append(marker.SessionId.IsTruthy).Append(',').Append(marker.SessionId.Text)
                .Append('|').Append(marker.AgentType.IsPresent).Append(',').Append(marker.AgentType.IsTruthy).Append(',').Append(marker.AgentType.Text)
                .Append('\n');
        }
        else
        {
            builder.Append("marker=null\n");
        }

        builder.Append("hasImage=").Append(facts.HasImage).Append('\n');
        builder.Append("hasAssistantOrTool=").Append(facts.HasAssistantOrTool).Append('\n');
        builder.Append("hadBom=").Append(facts.HadBom).Append('\n');
        builder.Append("firstSystemOrDeveloper=").Append(facts.FirstSystemOrDeveloperIndex).Append('\n');
        builder.Append("lastNonUser=").Append(facts.LastNonUserIndex).Append('\n');
        builder.Append("lastTool=").Append(facts.LastToolIndex).Append('\n');
        builder.Append("maxTokens=").Append(facts.MaxTokensNonNull).Append('\n');
        builder.Append("maxCompletionTokens=").Append(facts.MaxCompletionTokensNonNull).Append('\n');
        builder.Append("promptCacheRetentionPresent=").Append(facts.PromptCacheRetentionPresent).Append('\n');
        builder.Append("promptCacheRetentionNonNull=").Append(facts.PromptCacheRetentionNonNull).Append('\n');
        builder.Append("functionsNonNull=").Append(facts.FunctionsNonNull).Append('\n');
        builder.Append("toolsNonNull=").Append(facts.ToolsNonNull).Append('\n');
        builder.Append("functionCallNonNull=").Append(facts.FunctionCallNonNull).Append('\n');
        builder.Append("toolChoiceNonNull=").Append(facts.ToolChoiceNonNull).Append('\n');
        builder.Append("thinkingBudgetNonNull=").Append(facts.ThinkingBudgetNonNull).Append('\n');
        builder.Append("thinkingBudgetValue=").Append(facts.ThinkingBudgetValue.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("reasoningEffortNonNull=").Append(facts.ReasoningEffortNonNull).Append('\n');
        builder.Append("reasoningEffort=").Append(facts.ReasoningEffort ?? "<null>").Append('\n');
        builder.Append("streamTrue=").Append(facts.StreamTrue).Append('\n');
        builder.Append("streamOptionsNonNull=").Append(facts.StreamOptionsNonNull).Append('\n');
        builder.Append("toolsCount=").Append(facts.ToolsCount).Append('\n');
        builder.Append("functionsCount=").Append(facts.FunctionsCount).Append('\n');
        builder.Append("fallbackVision=").Append(facts.FallbackVision).Append('\n');
        builder.Append("effectiveToolCount=").Append(facts.EffectiveToolCount).Append('\n');
        builder.Append("parallelToolCalls=").Append(facts.ParallelToolCalls).Append('\n');
        builder.Append("reasoningEffortRequested=").Append(facts.ReasoningEffortRequested).Append('\n');
        builder.Append("structuredOutputRequested=").Append(facts.StructuredOutputRequested).Append('\n');
        builder.Append("messages=");
        if (facts.Messages is { } messages)
        {
            builder.Append(messages.Length);
            foreach (OpenAiChatRequestFacts.MessageFact message in messages)
            {
                builder.Append(';').Append((int)message.Role).Append(':').Append(message.Flags);
            }
        }
        else
        {
            builder.Append("<null>");
        }

        builder.Append('\n');
        builder.Append("lossy=");
        if (facts.LossyEffects is { } lossy)
        {
            builder.Append(lossy.Count);
            foreach (string effect in lossy)
            {
                builder.Append(';').Append(effect);
            }
        }
        else
        {
            builder.Append("<null>");
        }

        builder.Append('\n');
        builder.Append("genericMarks=").Append(facts.GenericFacts.HasAnyArrayRemovalMarks).Append('\n');
        int messageCount = facts.Messages?.Length ?? 0;
        for (int index = 0; index < messageCount; index++)
        {
            string path = $"messages[{index}]";
            builder.Append("generic[")
                .Append(index)
                .Append("]=")
                .Append(facts.GenericFacts.GetValue(path, "call_id") ?? "<null>")
                .Append(',')
                .Append(facts.GenericFacts.GetValue(path, "legacy_kind") ?? "<null>")
                .Append('\n');
        }

        builder.Append("root=").Append(Convert.ToHexString(JsonRewriteSerializer.Serialize(facts.Root))).Append('\n');
        return builder.ToString();
    }

    private static IEnumerable<string> GeneratedCorpus()
    {
        uint state = 0x5EED0005u;
        int Next(int bound)
        {
            state = (state * 1664525u) + 1013904223u;
            return (int)((state >> 8) % (uint)bound);
        }

        string Field(string name, string raw) => "\"" + name + "\":" + raw;
        string Map(params string[] fields) => "{" + string.Join(",", fields) + "}";
        string Arr(params string[] items) => "[" + string.Join(",", items) + "]";
        string MaybeExtra() => Next(3) switch
        {
            0 => "null",
            1 => "1",
            2 => "\"x\"",
            _ => "{}",
        };

        for (int index = 0; index < 600; index++)
        {
            var rootFields = new List<string> { Field("model", "\"m\"") };
            switch (index % 6)
            {
                case 0:
                    {
                        var parts = new List<string>();
                        int partCount = 1 + Next(3);
                        for (int partIndex = 0; partIndex < partCount; partIndex++)
                        {
                            var partFields = new List<string>();
                            if (Next(2) == 0)
                            {
                                var imageFields = new List<string> { Field("url", "\"http://x\"") };
                                int detail = Next(4);
                                if (detail > 0)
                                {
                                    imageFields.Add(Field("detail", detail switch { 1 => "\"low\"", 2 => "\"high\"", _ => "\"auto\"" }));
                                }

                                if (Next(2) == 0)
                                {
                                    imageFields.Add(Field("z", MaybeExtra()));
                                }

                                partFields.Add(Field("type", "\"image_url\""));
                                partFields.Add(Field("image_url", Map([.. imageFields])));
                                int textSlot = Next(5);
                                if (textSlot == 1)
                                {
                                    partFields.Add(Field("text", "null"));
                                }
                                else if (textSlot == 2)
                                {
                                    partFields.Add(Field("text", "5"));
                                }
                                else if (textSlot == 3)
                                {
                                    partFields.Add(Field("text", "\"ignored\""));
                                }
                            }
                            else
                            {
                                partFields.Add(Field("type", "\"text\""));
                                partFields.Add(Field("text", Next(4) == 0 ? "\"\"" : "\"t" + Next(4) + "\""));
                                int imageSlot = Next(5);
                                if (imageSlot == 1)
                                {
                                    partFields.Add(Field("image_url", "null"));
                                }
                                else if (imageSlot == 2)
                                {
                                    partFields.Add(Field("image_url", Map(Field("url", "5"))));
                                }
                                else if (imageSlot == 3)
                                {
                                    partFields.Add(Field("image_url", Map(Field("url", "\"u\""), Field("z", "1"))));
                                }
                            }

                            if (Next(3) == 0)
                            {
                                partFields.Add(Field("extra", MaybeExtra()));
                            }

                            parts.Add(Map([.. partFields]));
                        }

                        var messageFields = new List<string> { Field("role", "\"user\""), Field("content", Arr([.. parts])) };
                        if (Next(2) == 0)
                        {
                            messageFields.Add(Field("extra", MaybeExtra()));
                        }

                        rootFields.Add(Field("messages", Arr(Map([.. messageFields]))));
                        if (Next(3) == 0)
                        {
                            rootFields.Add(Field("stream", Next(3) switch { 0 => "null", 1 => "true", _ => "false" }));
                        }

                        break;
                    }

                case 1:
                    {
                        var messages = new List<string>
                        {
                            Map(Field("role", "\"user\""), Field("content", "\"q\"")),
                        };
                        switch (Next(4))
                        {
                            case 0:
                                {
                                    var functionFields = new List<string> { Field("name", "\"f\""), Field("arguments", "\"{}\"") };
                                    if (Next(2) == 0)
                                    {
                                        functionFields.Add(Field("extra", MaybeExtra()));
                                    }

                                    var toolCallFields = new List<string>
                                    {
                                        Field("id", "\"c\""),
                                        Field("type", "\"function\""),
                                        Field("function", Map([.. functionFields])),
                                    };
                                    if (Next(2) == 0)
                                    {
                                        toolCallFields.Add(Field("index", MaybeExtra()));
                                    }

                                    messages.Add(Map(
                                        Field("role", "\"assistant\""),
                                        Field("content", "null"),
                                        Field("tool_calls", Arr(Map([.. toolCallFields])))));
                                    messages.Add(Map(
                                        Field("role", "\"tool\""),
                                        Field("tool_call_id", "\"c\""),
                                        Field("content", Next(2) == 0 ? "null" : "\"ok\"")));
                                    break;
                                }

                            case 1:
                                {
                                    var functionCallFields = new List<string> { Field("name", "\"f\""), Field("arguments", "\"{}\"") };
                                    if (Next(2) == 0)
                                    {
                                        functionCallFields.Add(Field("extra", MaybeExtra()));
                                    }

                                    messages.Add(Map(
                                        Field("role", "\"assistant\""),
                                        Field("content", "null"),
                                        Field("function_call", Map([.. functionCallFields]))));
                                    messages.Add(Map(
                                        Field("role", "\"function\""),
                                        Field("name", "\"f\""),
                                        Field("content", "\"r\"")));
                                    break;
                                }

                            case 2:
                                messages.Add(Map(Field("role", "\"system\""), Field("content", Next(2) == 0 ? "null" : "\"sys\"")));
                                messages.Add(Map(Field("role", "\"developer\""), Field("content", "\"dev\"")));
                                messages.Add(Map(Field("role", "\"user\""), Field("content", "\"u\"")));
                                messages.Add(Map(Field("role", "\"assistant\""), Field("content", "\"\"")));
                                break;

                            default:
                                messages.Add(Map(
                                    Field("role", "\"user\""),
                                    Field("content", "\"x\""),
                                    Field("name", "\"bob\""),
                                    Field("tool_call_id", "\"t\"")));
                                messages.Add(Map(
                                    Field("role", "\"assistant\""),
                                    Field("content", "null"),
                                    Field("tool_calls", "[]")));
                                break;
                        }

                        if (Next(2) == 0)
                        {
                            var first = new List<string> { Field("role", "\"user\""), Field("content", "\"q\""), Field("extra", MaybeExtra()) };
                            messages[0] = Map([.. first]);
                        }

                        rootFields.Add(Field("messages", Arr([.. messages])));
                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("tools", "null"));
                        }

                        break;
                    }

                case 2:
                    {
                        rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                        bool includeTools = Next(5) != 0;
                        if (includeTools)
                        {
                            var functionFields = new List<string>
                            {
                                Field("name", "\"f\""),
                                Field("parameters", Next(2) == 0 ? "{}" : Map(Field("type", "\"object\""))),
                            };
                            if (Next(2) == 0)
                            {
                                functionFields.Add(Field("description", "\"d\""));
                            }

                            if (Next(2) == 0)
                            {
                                functionFields.Add(Field("strict", MaybeExtra()));
                            }

                            var toolFields = new List<string>
                            {
                                Field("type", "\"function\""),
                                Field("function", Map([.. functionFields])),
                            };
                            if (Next(2) == 0)
                            {
                                toolFields.Add(Field("extra", MaybeExtra()));
                            }

                            rootFields.Add(Field("tools", Arr(Map([.. toolFields]))));
                        }
                        else if (Next(2) == 0)
                        {
                            rootFields.Add(Field("tools", "null"));
                        }

                        switch (Next(5))
                        {
                            case 0:
                                rootFields.Add(Field("tool_choice", "null"));
                                break;
                            case 1:
                                rootFields.Add(Field("tool_choice", "\"auto\""));
                                break;
                            case 2:
                                rootFields.Add(Field("tool_choice", "\"none\""));
                                break;
                            case 3:
                                rootFields.Add(Field("tool_choice", "\"required\""));
                                break;
                            default:
                                if (includeTools)
                                {
                                    var choiceFunctionFields = new List<string> { Field("name", "\"f\"") };
                                    if (Next(2) == 0)
                                    {
                                        choiceFunctionFields.Add(Field("x", MaybeExtra()));
                                    }

                                    var choiceFields = new List<string>
                                    {
                                        Field("type", "\"function\""),
                                        Field("function", Map([.. choiceFunctionFields])),
                                    };
                                    if (Next(2) == 0)
                                    {
                                        choiceFields.Add(Field("y", MaybeExtra()));
                                    }

                                    rootFields.Add(Field("tool_choice", Map([.. choiceFields])));
                                }

                                break;
                        }

                        break;
                    }

                case 3:
                    {
                        rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                        var functionFields = new List<string> { Field("name", "\"f\"") };
                        switch (Next(3))
                        {
                            case 1:
                                functionFields.Add(Field("parameters", "{}"));
                                break;
                            case 2:
                                functionFields.Add(Field("parameters", Map(Field("type", "\"object\""))));
                                break;
                        }

                        if (Next(2) == 0)
                        {
                            functionFields.Add(Field("description", "\"d\""));
                        }

                        if (Next(2) == 0)
                        {
                            functionFields.Add(Field("extra", MaybeExtra()));
                        }

                        rootFields.Add(Field("functions", Arr(Map([.. functionFields]))));
                        rootFields.Add(Field("function_call", Next(3) switch
                        {
                            0 => "\"auto\"",
                            1 => "\"none\"",
                            _ => Map(Field("name", "\"f\"")),
                        }));
                        if (Next(3) == 0)
                        {
                            rootFields.Add(Field("tools", "null"));
                        }

                        break;
                    }

                case 4:
                    {
                        rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                        rootFields.Add(Field("stream", Next(3) switch { 0 => "null", 1 => "true", _ => "false" }));
                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("max_tokens", Next(2) == 0 ? "null" : Next(100).ToString(CultureInfo.InvariantCulture)));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("max_completion_tokens", Next(2) == 0 ? "null" : Next(100).ToString(CultureInfo.InvariantCulture)));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("prompt_cache_retention", Next(2) == 0 ? "null" : "\"24h\""));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("stream_options", MaybeExtra()));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("stop", Next(3) switch
                            {
                                0 => "null",
                                1 => "\"END\"",
                                _ => Arr("\"a\"", "\"b\""),
                            }));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("temperature", Next(2) == 0 ? "null" : "0.5"));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("top_p", Next(2) == 0 ? "null" : "0.5"));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("logit_bias", Next(3) switch
                            {
                                0 => "null",
                                1 => Map(Field("12", "100")),
                                _ => Map(Field("0", "-100")),
                            }));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("response_format", Next(3) switch
                            {
                                0 => "null",
                                1 => Map(Field("type", "\"json_object\"")),
                                _ => Map(Field("type", "\"json_object\""), Field("extra", MaybeExtra())),
                            }));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("reasoning_effort", Next(3) switch { 0 => "null", 1 => "\"low\"", _ => "\"max\"" }));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("thinking_budget", Next(2) == 0 ? "null" : (1 + Next(8000)).ToString(CultureInfo.InvariantCulture)));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("seed", Next(2) == 0 ? "null" : (-Next(100)).ToString(CultureInfo.InvariantCulture)));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("n", Next(2) == 0 ? "null" : (1 + Next(3)).ToString(CultureInfo.InvariantCulture)));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("user", Next(2) == 0 ? "null" : "\"u\""));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("metadata", MaybeExtra()));
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("unknown_" + Next(4).ToString(CultureInfo.InvariantCulture), MaybeExtra()));
                        }

                        break;
                    }

                default:
                    {
                        switch (Next(10))
                        {
                            case 0:
                                rootFields.Add(Field("messages", Arr(Map(
                                    Field("role", "\"user\""),
                                    Field("content", Arr(Map(Field("type", "\"text\""), Field("text", "null"))))))));
                                break;
                            case 1:
                                rootFields.Add(Field("messages", Arr(Map(
                                    Field("role", "\"user\""),
                                    Field("content", Arr(Map(
                                        Field("type", "\"image_url\""),
                                        Field("image_url", Map(Field("url", "\"u\""), Field("detail", "\"max\""))))))))));
                                break;
                            case 2:
                                rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "1")))));
                                break;
                            case 3:
                                rootFields.Add(Field("messages", Arr(Map(Field("role", "\"weird\""), Field("content", "\"x\"")))));
                                break;
                            case 4:
                                rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                                rootFields.Add(Field("tools", Arr(Map(
                                    Field("type", "\"function\""),
                                    Field("function", Map(Field("name", "\"f\"")))))));
                                break;
                            case 5:
                                rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                                rootFields.Add(Field("tool_choice", Map(
                                    Field("type", "\"function\""),
                                    Field("function", Map(Field("name", "\"missing\""))))));
                                break;
                            case 6:
                                rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                                rootFields.Add(Field("top_k", "1"));
                                break;
                            case 7:
                                rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                                rootFields.Add(Field("max_tokens", "-1"));
                                break;
                            case 8:
                                rootFields.Add(Field("messages", Arr(Map(
                                    Field("role", "\"user\""),
                                    Field("content", "\"x\""),
                                    Field("tool_calls", "[]")))));
                                break;
                            default:
                                rootFields[0] = Field("model", "\"\"");
                                rootFields.Add(Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))));
                                break;
                        }

                        if (Next(2) == 0)
                        {
                            rootFields.Add(Field("unknown", MaybeExtra()));
                        }

                        break;
                    }
            }

            yield return Map([.. rootFields]);
        }

        string[] toolsF = [Field("tools", Arr(Map(Field("type", "\"function\""), Field("function", Map(Field("name", "\"f\""), Field("parameters", "{}"))))))];
        string[] functionsF = [Field("functions", Arr(Map(Field("name", "\"f\""), Field("parameters", "{}"))))];
        string[] toolsCurAndFunctionsLegacy =
        [
            Field("tools", Arr(Map(Field("type", "\"function\""), Field("function", Map(Field("name", "\"cur\""), Field("parameters", "{}")))))),
            Field("functions", Arr(Map(Field("name", "\"legacy\"")))),
        ];
        string[] toolsNullAndFunctionsF = [Field("tools", "null"), .. functionsF];
        string[] toolsEmptyAndFunctionsF = [Field("tools", "[]"), .. functionsF];
        string[] functionsEmpty = [Field("functions", "[]")];
        string[] functionsLegacy = [Field("functions", Arr(Map(Field("name", "\"legacy\""))))];
        string[][] declarations = [[], toolsF, functionsF, toolsCurAndFunctionsLegacy, toolsNullAndFunctionsF, toolsEmptyAndFunctionsF, functionsEmpty, functionsLegacy];
        string[][] references =
        [
            [],
            [Field("tool_choice", "\"auto\"")],
            [Field("tool_choice", Map(Field("type", "\"function\""), Field("function", Map(Field("name", "\"f\"")))))],
            [Field("tool_choice", Map(Field("type", "\"function\""), Field("function", Map(Field("name", "\"legacy\"")))))],
            [Field("tool_choice", Map(Field("type", "\"function\""), Field("function", Map(Field("name", "\"missing\"")))))],
            [Field("function_call", "\"auto\"")],
            [Field("function_call", "\"none\"")],
            [Field("function_call", Map(Field("name", "\"f\"")))],
            [Field("function_call", Map(Field("name", "\"missing\"")))],
            [Field("tool_choice", Map(Field("type", "\"function\""), Field("function", Map(Field("name", "\"f\""))))), Field("function_call", Map(Field("name", "\"missing\"")))],
            [Field("tool_choice", "\"none\""), Field("function_call", Map(Field("name", "\"missing\"")))],
            [Field("tool_choice", "null"), Field("function_call", Map(Field("name", "\"f\"")))],
            [Field("tool_choice", "null"), Field("function_call", Map(Field("name", "\"missing\"")))],
        ];
        foreach (string[] declaration in declarations)
        {
            foreach (string[] reference in references)
            {
                var fields = new List<string>
                {
                    Field("model", "\"m\""),
                    Field("messages", Arr(Map(Field("role", "\"user\""), Field("content", "\"x\"")))),
                };
                fields.AddRange(declaration);
                fields.AddRange(reference);
                yield return Map([.. fields]);
            }
        }
    }
}
