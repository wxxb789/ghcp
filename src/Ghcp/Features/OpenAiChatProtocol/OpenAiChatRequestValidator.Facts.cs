using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

public sealed partial class OpenAiChatRequestValidator
{
    private static OpenAiChatRequestFacts BuildFacts(JsonRewriteNode root, bool hadBom)
    {
        JsonRewriteNode messages = root.FindProperty("messages")!;
        LegacyFunctionPairing pairing = ComputeLegacyFunctionPairing(messages);
        var genericFacts = new RequestFacts();

        foreach ((int index, (string callId, string kind)) in pairing.Messages)
        {
            string path = $"messages[{index}]";
            genericFacts.SetValue(path, "call_id", callId);
            genericFacts.SetValue(path, "legacy_kind", kind);
        }

        SubagentMarkerPayload? marker = null;
        int? firstSystemOrDeveloper = null;
        int? lastNonUser = null;
        bool hasImage = false;
        bool hasAssistantOrTool = false;

        for (int index = 0; index < messages.Elements!.Count; index++)
        {
            JsonRewriteNode message = messages.Elements[index];
            string? rawRole = GetStringProperty(message, "role");
            string? role = rawRole == "function" ? "tool" : rawRole;

            JsonRewriteNode? toolCalls = message.FindProperty("tool_calls");
            bool assistantWithToolCalls = rawRole == "assistant"
                && (toolCalls is not null && toolCalls.Kind != JsonRewriteNodeKind.Null
                    ? toolCalls is { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 }
                    : message.FindProperty("function_call") is { Kind: JsonRewriteNodeKind.ObjectValue });

            (bool isNull, bool emptied, bool messageHasImage, SubagentMarkerPayload? messageMarker) =
                AnalyzeMessageContent(message.FindProperty("content"));
            marker ??= messageMarker;

            bool survives;
            if (assistantWithToolCalls)
            {
                survives = true;
            }
            else if (isNull)
            {
                survives = rawRole != "user";
            }
            else
            {
                survives = !emptied;
            }

            if (!survives)
            {
                continue;
            }

            if (role is "system" or "developer")
            {
                firstSystemOrDeveloper ??= index;
            }

            if (role != "user")
            {
                lastNonUser = index;
            }

            if (role is "assistant" or "tool")
            {
                hasAssistantOrTool = true;
            }

            if (messageHasImage)
            {
                hasImage = true;
            }
        }

        int? lastToolIndex = LastToolIndex(root);

        return new OpenAiChatRequestFacts
        {
            Root = root,
            Model = GetStringProperty(root, "model")!,
            GenericFacts = genericFacts,
            HasMarker = marker is not null,
            Marker = marker,
            HasImage = hasImage,
            HasAssistantOrTool = hasAssistantOrTool,
            HadBom = hadBom,
            FirstSystemOrDeveloperIndex = firstSystemOrDeveloper,
            LastNonUserIndex = lastNonUser,
            LastToolIndex = lastToolIndex,
        };
    }

    private static int? LastToolIndex(JsonRewriteNode root)
    {
        JsonRewriteNode? tools = root.FindProperty("tools");
        if (tools is { Kind: JsonRewriteNodeKind.Array })
        {
            return tools.Elements!.Count > 0 ? tools.Elements.Count - 1 : null;
        }

        if (tools is null or { Kind: JsonRewriteNodeKind.Null })
        {
            JsonRewriteNode? functions = root.FindProperty("functions");
            if (functions is { Kind: JsonRewriteNodeKind.Array } && functions.Elements!.Count > 0)
            {
                return functions.Elements.Count - 1;
            }
        }

        return null;
    }

    private static (bool IsNull, bool Emptied, bool HasImage, SubagentMarkerPayload? Marker) AnalyzeMessageContent(JsonRewriteNode? content)
    {
        if (content is null)
        {
            return (false, true, false, null);
        }

        if (content.Kind == JsonRewriteNodeKind.Null)
        {
            return (true, false, false, null);
        }

        if (content.Kind == JsonRewriteNodeKind.StringValue)
        {
            if (!content.TryGetString(out string? text) || text is null)
            {
                return (false, true, false, null);
            }

            string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? marker);
            return (false, stripped.Length == 0, false, marker);
        }

        if (content.Kind != JsonRewriteNodeKind.Array)
        {
            return (false, false, false, null);
        }

        bool hasContent = false;
        bool hasImage = false;
        SubagentMarkerPayload? firstMarker = null;
        foreach (JsonRewriteNode part in content.Elements!)
        {
            if (part.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                hasContent = true;
                continue;
            }

            string? type = GetStringProperty(part, "type");
            if (type == "image_url")
            {
                hasContent = true;
                hasImage = true;
                continue;
            }

            if (type == "text" && part.FindProperty("text") is { Kind: JsonRewriteNodeKind.StringValue } textNode
                && textNode.TryGetString(out string? text) && text is not null)
            {
                string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? partMarker);
                firstMarker ??= partMarker;
                if (stripped.Length > 0)
                {
                    hasContent = true;
                }
            }
            else
            {
                hasContent = true;
            }
        }

        return (false, !hasContent, hasImage, firstMarker);
    }

    private static string? GetStringProperty(JsonRewriteNode node, string name)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return null;
        }

        JsonRewriteNode? value = node.FindProperty(name);
        return value is { Kind: JsonRewriteNodeKind.StringValue } && value.TryGetString(out string? text) ? text : null;
    }

    public const string LegacyMaxTokensKey = "max_tokens";
}
