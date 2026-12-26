using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public static partial class OpenAiResponsesRequestDecoder
{
    private static ParsedCall ParseFunctionCallItem(
        JsonRewriteNode item,
        string path,
        List<string> effects,
        OpenAiResponsesTranslationTarget target)
    {
        AssertKnownKeys(item, FunctionCallKeys, path, target);
        string callId = RequiredString(item.FindProperty("call_id"), $"{path}.call_id");
        string name = RequiredString(item.FindProperty("name"), $"{path}.name");
        string? ns = OptionalString(item.FindProperty("namespace"), $"{path}.namespace");
        JsonRewriteNode? id = item.FindProperty("id");
        if (IsNonNull(id))
        {
            _ = OptionalString(id, $"{path}.id");
            effects.Add("lossy_response_item_metadata");
        }

        JsonRewriteNode? argumentsNode = item.FindProperty("arguments");
        if (argumentsNode is not { Kind: JsonRewriteNodeKind.StringValue } || !argumentsNode.TryGetString(out string? arguments))
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments must be a JSON string.");
        }

        JsonRewriteNode? status = item.FindProperty("status");
        if (IsNonNull(status) && StringValue(status) != "completed")
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.status={JsValueText(status)} is unresolved.");
        }

        JsonRewriteParseResult parsedArguments;
        try
        {
            parsedArguments = JsonRewriteParser.Parse(Encoding.UTF8.GetBytes(arguments ?? string.Empty), rejectDuplicateKeys: false);
        }
        catch (JsonException)
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments is not valid JSON.");
        }

        if (!parsedArguments.Success)
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments is not valid JSON.");
        }

        if (parsedArguments.Root is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.arguments must decode to a JSON object.");
        }

        byte[] bytes = Encoding.UTF8.GetBytes(arguments ?? string.Empty);
        return new ParsedCall(false, callId, name, ns, arguments ?? string.Empty, bytes);
    }

    private static ParsedCall ParseCustomCallItem(
        JsonRewriteNode item,
        string path,
        List<string> effects,
        OpenAiResponsesTranslationTarget target)
    {
        AssertKnownKeys(item, CustomCallKeys, path, target);
        string callId = RequiredString(item.FindProperty("call_id"), $"{path}.call_id");
        string name = RequiredString(item.FindProperty("name"), $"{path}.name");
        string? ns = OptionalString(item.FindProperty("namespace"), $"{path}.namespace");
        JsonRewriteNode? id = item.FindProperty("id");
        if (IsNonNull(id))
        {
            _ = OptionalString(id, $"{path}.id");
            effects.Add("lossy_response_item_metadata");
        }

        string input = RequiredText(item.FindProperty("input"), $"{path}.input");
        JsonRewriteNode? status = item.FindProperty("status");
        if (IsNonNull(status) && StringValue(status) != "completed")
        {
            throw TranslationFail("invalid_custom_tool_call", $"{path}.status={JsValueText(status)} is unresolved.");
        }

        byte[] bytes = CustomWrapper(input);
        return new ParsedCall(true, callId, name, ns, Encoding.UTF8.GetString(bytes), bytes);
    }

    private static byte[] CustomWrapper(string input)
    {
        var buffer = new ArrayBufferWriter<byte>(input.Length + 16);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("input");
            JsJsonWriter.WriteString(writer, input);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static ParsedOutput ParseOutputItem(
        JsonRewriteNode item,
        string path,
        bool isCustom,
        List<string> effects,
        OpenAiResponsesTranslationTarget target)
    {
        AssertKnownKeys(item, ToolOutputKeys, path, target);
        string callId = RequiredString(item.FindProperty("call_id"), $"{path}.call_id");
        JsonRewriteNode? nameNode = item.FindProperty("name");
        string? name = nameNode is null || nameNode.Kind == JsonRewriteNodeKind.Null
            ? null
            : RequiredString(nameNode, $"{path}.name");
        string? ns = OptionalString(item.FindProperty("namespace"), $"{path}.namespace");
        JsonRewriteNode? id = item.FindProperty("id");
        if (IsNonNull(id))
        {
            _ = OptionalString(id, $"{path}.id");
            effects.Add("lossy_response_item_metadata");
        }

        JsonRewriteNode? status = item.FindProperty("status");
        if (IsNonNull(status) && StringValue(status) != "completed")
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.status={JsValueText(status)} is unresolved.");
        }

        if (isCustom)
        {
            string text = RequiredText(item.FindProperty("output"), $"{path}.output");
            return new ParsedOutput(true, callId, name, ns, [new ConversationPart.TextPart(ConversationText.FromOwned(text))]);
        }

        JsonRewriteNode? output = item.FindProperty("output");
        if (output is null || output.Kind == JsonRewriteNodeKind.Null)
        {
            throw TranslationFail("invalid_function_call_history", $"{path}.output is required.");
        }

        return new ParsedOutput(false, callId, name, ns, ParseContentBlocks(output, $"{path}.output", effects, target));
    }

    private static void ParseReasoningItem(
        JsonRewriteNode item,
        string path,
        List<string> effects,
        OpenAiResponsesTranslationTarget target)
    {
        AssertKnownKeys(item, ReasoningKeys, path, target);
        JsonRewriteNode? encrypted = item.FindProperty("encrypted_content");
        if (IsNonNull(encrypted))
        {
            throw TranslationFail(
                "unsupported_encrypted_reasoning",
                $"{path}.encrypted_content cannot be decrypted or replayed through Chat.");
        }

        JsonRewriteNode? summary = item.FindProperty("summary");
        if (IsNonNull(summary))
        {
            if (summary!.Kind != JsonRewriteNodeKind.Array)
            {
                throw TranslationFail("unsupported_responses_field", $"{path}.summary must be an array.");
            }

            for (int index = 0; index < summary.Elements!.Count; index++)
            {
                JsonRewriteNode value = summary.Elements[index];
                string summaryPath = $"{path}.summary[{index}]";
                if (value.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw TranslationFail("unsupported_responses_field", $"{summaryPath} must be an object.");
                }

                AssertKnownKeys(value, SummaryItemKeys, summaryPath, target);
                if (StringValue(value.FindProperty("type")) != "summary_text"
                    || value.FindProperty("text") is not { Kind: JsonRewriteNodeKind.StringValue })
                {
                    throw TranslationFail(
                        "unsupported_responses_field",
                        $"{summaryPath} is not a summary_text item.");
                }
            }
        }

        effects.Add("lossy_reasoning_omitted_from_prompt");
    }
}

