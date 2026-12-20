using System.Text;
using System.Text.Json;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotChatWire;

public static partial class CopilotChatRequestEncoder
{
    private readonly record struct ChatProjectedMessage(
        ConversationRole Role,
        ReadOnlyMemory<ConversationPart> Parts,
        ConversationPart.ToolResultPart? ToolResult = null);

    private static List<ChatProjectedMessage> ProjectMessages(
        ConversationRequest request,
        List<string> effects,
        out int? firstSystem,
        out int? lastNonUser,
        out bool hasAssistantOrTool)
    {
        var messages = new List<ChatProjectedMessage>(request.Turns.Length + 1);
        int? firstSystemIndex = null;
        int? lastNonUserIndex = null;
        bool agent = false;

        void Add(ConversationRole role, ReadOnlyMemory<ConversationPart> parts, ConversationPart.ToolResultPart? result = null)
        {
            if (role == ConversationRole.System)
            {
                firstSystemIndex ??= messages.Count;
            }

            if (role != ConversationRole.User)
            {
                lastNonUserIndex = messages.Count;
            }

            messages.Add(new ChatProjectedMessage(role, parts, result));
        }

        if (request.Instructions.Length != 0)
        {
            Add(ConversationRole.System, request.Instructions);
        }

        foreach (ConversationTurn turn in request.Turns)
        {
            ConversationPart[] parts = turn.Parts;
            switch (turn.Role)
            {
                case ConversationRole.User:
                    int start = 0;
                    for (int index = 0; index < parts.Length; index++)
                    {
                        if (parts[index] is ConversationPart.ToolResultPart result)
                        {
                            if (index > start)
                            {
                                Add(ConversationRole.User, parts.AsMemory(start, index - start));
                            }

                            Add(ConversationRole.Tool, result.Parts, result);
                            start = index + 1;
                        }
                    }

                    if (start < parts.Length)
                    {
                        Add(ConversationRole.User, parts.AsMemory(start));
                    }

                    break;
                case ConversationRole.Assistant:
                    agent = true;
                    Add(ConversationRole.Assistant, parts);
                    bool hadCall = false;
                    bool hadResult = false;
                    bool reordered = false;
                    foreach (ConversationPart part in parts)
                    {
                        switch (part)
                        {
                            case ConversationPart.ToolCallPart:
                                reordered |= hadResult;
                                hadCall = true;
                                break;
                            case ConversationPart.ToolResultPart toolResult:
                                Add(ConversationRole.Tool, toolResult.Parts, toolResult);
                                hadResult = true;
                                break;
                            default:
                                reordered |= hadCall || hadResult;
                                if (part is ConversationPart.ReasoningPart)
                                {
                                    effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.ReasoningHistory));
                                }

                                break;
                        }
                    }

                    if (reordered)
                    {
                        effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.AssistantInterleaving));
                    }

                    break;
                case ConversationRole.System:
                    bool hasPromptContent = false;
                    foreach (ConversationPart part in parts)
                    {
                        if (part is ConversationPart.ToolAdditionPart)
                        {
                            effects.Add(IgnoredFieldList.Effect(
                                AnthropicRequestField.ToolAdditionReference, "messages[*].content[*].tool_addition"));
                        }
                        else
                        {
                            hasPromptContent |= IsPromptContent(part);
                        }
                    }

                    if (hasPromptContent)
                    {
                        Add(ConversationRole.System, parts);
                    }

                    break;
                case ConversationRole.Tool:
                    agent = true;
                    foreach (ConversationPart part in parts)
                    {
                        if (part is not ConversationPart.ToolResultPart result)
                        {
                            throw new NotSupportedException("A Chat tool turn requires tool result parts.");
                        }

                        Add(ConversationRole.Tool, result.Parts, result);
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(request), "Unexpected conversation role.");
            }
        }

        firstSystem = firstSystemIndex;
        lastNonUser = lastNonUserIndex;
        hasAssistantOrTool = agent; // Infer from normalized turns, before user tool-result splitting.
        return messages;
    }

    private static bool WriteMessage(Utf8JsonWriter writer, ChatProjectedMessage message, bool cache, List<string> effects)
    {
        writer.WriteStartObject();
        writer.WriteString("role", message.Role switch
        {
            ConversationRole.User => "user",
            ConversationRole.Assistant => "assistant",
            ConversationRole.Tool => "tool",
            ConversationRole.System => "system",
            _ => throw new ArgumentOutOfRangeException(nameof(message)),
        });

        if (message.ToolResult is { } result)
        {
            WriteText(writer, "tool_call_id", result.CallId);
            if (result.IsError is not null)
            {
                effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.ToolResultErrorFlag));
            }
        }

        writer.WritePropertyName("content");
        bool hasImage = false;
        if (message.ToolResult?.ContentJson is { } rawResult)
        {
            effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.ServerToolResultContent));
            JsJsonWriter.WriteString(writer, JsJsonWriter.Stringify(rawResult.Span));
        }
        else
        {
            hasImage = WriteContent(writer, message.Parts.Span, message.Role == ConversationRole.Tool, effects);
        }

        if (message.Role == ConversationRole.Assistant)
        {
            WriteToolCalls(writer, message.Parts.Span);
        }

        if (cache)
        {
            WriteShapingValue(writer, CopilotChatRequestShaping.CacheControlKey, CopilotChatRequestShaping.CacheControl);
        }

        writer.WriteEndObject();
        return hasImage;
    }

    private static bool WriteContent(Utf8JsonWriter writer, ReadOnlySpan<ConversationPart> parts, bool inToolResult, List<string> effects)
    {
        int count = 0;
        ConversationPart? first = null;
        bool hasImage = false;
        foreach (ConversationPart part in parts)
        {
            if (IsPromptContent(part))
            {
                first ??= part;
                count++;
                hasImage |= part is ConversationPart.ImagePart;
            }
        }

        if (count == 0)
        {
            writer.WriteNullValue();
        }
        else if (count == 1 && !hasImage)
        {
            WritePromptText(writer, first!, inToolResult, effects);
        }
        else
        {
            writer.WriteStartArray();
            foreach (ConversationPart part in parts)
            {
                if (!IsPromptContent(part))
                {
                    continue;
                }

                writer.WriteStartObject();
                if (part is ConversationPart.ImagePart image)
                {
                    writer.WriteString("type", "image_url");
                    writer.WriteStartObject("image_url");
                    writer.WritePropertyName("url");
                    if (image.Url is { } url)
                    {
                        url.WriteTo(writer);
                    }
                    else
                    {
                        JsJsonWriter.WriteString(writer, $"data:{image.MediaType!.Value.Decode()};base64,{image.Base64!.Value.Decode()}");
                    }

                    WriteOptionalText(writer, "detail", image.Detail);
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteString("type", "text");
                    writer.WritePropertyName("text");
                    WritePromptText(writer, part, inToolResult, effects);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return hasImage;
    }

    private static bool IsPromptContent(ConversationPart part) => part is
        ConversationPart.TextPart or ConversationPart.ImagePart or ConversationPart.SearchResultPart
        or ConversationPart.DocumentPart or ConversationPart.ToolReferencePart or ConversationPart.ToolRemovalPart;

    private static void WritePromptText(Utf8JsonWriter writer, ConversationPart part, bool inToolResult, List<string> effects)
    {
        string flattened;
        switch (part)
        {
            case ConversationPart.TextPart text:
                text.Text.WriteTo(writer);
                return;
            case ConversationPart.DocumentPart document:
                effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.Document));
                flattened = FormatDocument(document, inToolResult);
                break;
            case ConversationPart.SearchResultPart search:
                effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.SearchResult));
                flattened = FormatSearchResult(search);
                break;
            case ConversationPart.ToolReferencePart reference:
                effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.ToolReference));
                flattened = $"[tool reference: {reference.Name.Decode()}]";
                break;
            case ConversationPart.ToolRemovalPart removal:
                effects.Add(IgnoredFieldList.Effect(AnthropicRequestField.ToolRemoval));
                string? server = removal.ServerName?.Decode();
                string name = removal.Name.Decode();
                string label = string.IsNullOrEmpty(server)
                    ? (name.Length == 0 ? "unknown tool" : name)
                    : (name.Length == 0 ? server : $"{server}/{name}");
                flattened = $"[tool removed: {label}]";
                break;
            default:
                throw new NotSupportedException("The conversation part has no Chat text representation.");
        }

        JsJsonWriter.WriteString(writer, flattened);
    }

    private static string FormatDocument(ConversationPart.DocumentPart document, bool inToolResult)
    {
        if (!inToolResult)
        {
            return $"[document attachment omitted: {document.SourceType.Decode()}]";
        }

        if (document.Text is { } content)
        {
            string value = TrimJs(content.Decode());
            return value.Length == 0 ? "[document]" : "[document]\n" + value;
        }

        return document.Reference is { } reference ? $"[document: {reference.Decode()}]" : "[document]";
    }

    private static string FormatSearchResult(ConversationPart.SearchResultPart search)
    {
        var text = new StringBuilder("[search result]\nTitle: ");
        text.Append(search.Title.Decode()).Append("\nSource: ").Append(search.Source.Decode());
        string separator = "\nContent:\n";
        foreach (ConversationText content in search.Content)
        {
            string part = TrimJs(content.Decode());
            if (part.Length != 0)
            {
                text.Append(separator).Append(part);
                separator = "\n";
            }
        }

        return text.ToString();
    }

    private static string TrimJs(string value) => SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(value));

    private static void WriteToolCalls(Utf8JsonWriter writer, ReadOnlySpan<ConversationPart> parts)
    {
        bool started = false;
        foreach (ConversationPart part in parts)
        {
            if (part is not ConversationPart.ToolCallPart call)
            {
                continue;
            }

            if (!started)
            {
                writer.WriteStartArray("tool_calls");
                started = true;
            }

            writer.WriteStartObject();
            WriteText(writer, "id", call.CallId);
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            WriteText(writer, "name", call.Name);
            writer.WritePropertyName("arguments");
            JsJsonWriter.WriteString(writer, JsJsonWriter.Stringify(call.ArgumentsJson.Span));
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (started)
        {
            writer.WriteEndArray();
        }
    }
}
