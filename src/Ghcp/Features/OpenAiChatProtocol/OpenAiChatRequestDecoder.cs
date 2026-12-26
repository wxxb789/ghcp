using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>Decodes one validated Chat client request into canonical IR for a translated target wire.</summary>
public static class OpenAiChatRequestDecoder
{
    private const string StopMessage = "Chat stop cannot be forwarded through the Responses execution path.";
    private const string RemoteImageMessage =
        "The selected Copilot endpoint does not support external image URLs on the Responses API. Use file_id or data URL image input instead.";

    private static readonly HashSet<string> KnownRootFields = new(StringComparer.Ordinal)
    {
        "model", "messages", "tools", "functions", "tool_choice", "function_call",
        "max_tokens", "max_completion_tokens", "temperature", "top_p", "stop", "stream",
        "stream_options", "response_format", "reasoning_effort", "thinking_budget", "user",
        "parallel_tool_calls", "n", "frequency_penalty", "presence_penalty", "logit_bias",
        "logprobs", "top_logprobs", "seed",
    };

    private static readonly HashSet<string> KnownMessageFields = new(StringComparer.Ordinal)
    {
        "role", "content", "tool_calls", "tool_call_id", "name", "function_call",
    };

    private static readonly HashSet<string> KnownToolCallFields = new(StringComparer.Ordinal) { "id", "type", "function" };

    private static readonly HashSet<string> KnownFunctionFields = new(StringComparer.Ordinal) { "name", "arguments" };

    public static OpenAiChatDecoded Decode(
        RequestBufferLease lease,
        OpenAiChatRequestFacts facts,
        ModelProfile profile,
        string resolvedModel,
        CopilotRequestContext clientContext,
        UpstreamWire targetWire)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clientContext);

        JsonRewriteNode root = facts.Root;
        var effects = new List<string>();
        var extensions = new List<ConversationExtension>();
        foreach (JsonRewriteProperty property in root.Properties!)
        {
            if (!KnownRootFields.Contains(property.Name))
            {
                AddExtension(extensions, property.Name, property.Value);
            }
        }

        ConversationPart[] instructions = [];
        ConversationTurn[] turns = DecodeMessages(
            root,
            effects,
            extensions,
            out List<(int Message, int Content, string Url)> remoteImages,
            out bool invalidToolArguments);
        ConversationToolDeclaration[]? tools = DecodeTools(root, effects, extensions);
        (ConversationToolChoice? toolChoice, bool? parallelToolCalls) = DecodeToolsAndChoice(root, effects, extensions);
        ConversationOutputFormat? outputFormat = DecodeOutputFormat(root, effects, extensions);

        double? maxCompletionTokens = ReadNumber(root, "max_completion_tokens");
        double? maxTokens = ReadNumber(root, "max_tokens");
        double? maxOutputTokens = maxCompletionTokens;
        if (maxTokens is not null)
        {
            effects.Add("deprecated_field_upgraded:max_tokens");
            maxOutputTokens ??= maxTokens;
        }

        ConversationText? user = ReadText(root, "user");
        if (user is { } userValue && targetWire == UpstreamWire.CopilotResponses)
        {
            (string? safety, string? promptCacheKey) = ParseUserId(userValue.Decode());
            if (safety is null && promptCacheKey is null)
            {
                effects.Add("lossy_field_ignored:user");
            }
        }

        (ConversationReasoningMode mode, double? budget) = DecodeReasoning(root);
        bool includeUsage = DecodeStreamOptions(root, effects, extensions);
        effects.AddRange(ReadSampling(root));

        var request = new ConversationRequest(facts.Model, resolvedModel)
        {
            Instructions = instructions,
            Turns = turns,
            Tools = tools,
            ToolChoice = toolChoice,
            ParallelToolCalls = parallelToolCalls,
            Generation = new ConversationGeneration
            {
                MaxOutputTokens = maxOutputTokens,
                Temperature = ReadNumber(root, "temperature"),
                TopP = ReadNumber(root, "top_p"),
                StopSequences = DecodeStop(root),
            },
            Reasoning = new ConversationReasoning(mode, budget, ReadText(root, "reasoning_effort")),
            OutputFormat = outputFormat,
            Streaming = new ConversationStreaming(DecodeStream(root), includeUsage),
            Metadata = new ConversationMetadata { User = user },
            ClientContext = BuildClientContext(clientContext, facts),
            Extensions = new ConversationExtensions { Fields = extensions.ToArray() },
        };

        ApplyTargetRejections(request, targetWire, effects, remoteImages, invalidToolArguments);
        return new OpenAiChatDecoded(request, effects);
    }

    private static ConversationTurn[] DecodeMessages(
        JsonRewriteNode root,
        List<string> effects,
        List<ConversationExtension> extensions,
        out List<(int Message, int Content, string Url)> remoteImages,
        out bool invalidToolArguments)
    {
        remoteImages = [];
        invalidToolArguments = false;
        JsonRewriteNode? messagesNode = root.FindProperty("messages");
        if (messagesNode is not { Kind: JsonRewriteNodeKind.Array } array)
        {
            return [];
        }

        var turns = new List<ConversationTurn>(array.Elements!.Count);
        var pendingAssistantCalls = new Stack<string>();
        List<(int Message, int Content, string Url)> foundImages = [];
        bool hasInvalidToolArguments = false;

        for (int index = 0; index < array.Elements.Count; index++)
        {
            JsonRewriteNode message = array.Elements[index];
            string path = $"messages[{index}]";
            string role = ReadString(message, "role") ?? string.Empty;
            JsonRewriteNode? toolCallsNode = message.FindProperty("tool_calls");
            bool hasToolCalls = toolCallsNode is not null && toolCallsNode.Kind != JsonRewriteNodeKind.Null;
            JsonRewriteNode? functionCallNode = message.FindProperty("function_call");
            bool functionCallObject = role == "assistant" && functionCallNode is { Kind: JsonRewriteNodeKind.ObjectValue };

            foreach (JsonRewriteProperty property in message.Properties!)
            {
                if (!KnownMessageFields.Contains(property.Name))
                {
                    AddExtension(extensions, path + "." + property.Name, property.Value);
                }
            }

            if (functionCallObject)
            {
                effects.Add("deprecated_field_upgraded:messages[*].function_call");
                pendingAssistantCalls.Push($"call_fn_{index}");
            }

            ConversationPart[] contentParts = DecodeContent(
                message.FindProperty("content"),
                path,
                index,
                effects,
                extensions,
                foundImages);

            if (role == "tool")
            {
                string callId = ReadString(message, "tool_call_id") ?? string.Empty;
                JsonRewriteNode? contentNode = message.FindProperty("content");
                var result = new ConversationPart.ToolResultPart(
                    ConversationText.FromOwned(callId),
                    contentParts)
                {
                    ContentText = contentNode is { Kind: JsonRewriteNodeKind.StringValue } stringNode
                        ? ConversationText.FromOwned(stringNode.TryGetString(out string? text) ? text ?? string.Empty : string.Empty)
                        : null,
                };
                turns.Add(new ConversationTurn(ConversationRole.Tool, [result]));
                continue;
            }

            if (role == "function")
            {
                effects.Add("deprecated_field_upgraded:messages[*].role");
                string callId = pendingAssistantCalls.Count > 0
                    ? pendingAssistantCalls.Pop()
                    : $"call_fn_{index}";
                JsonRewriteNode? contentNode = message.FindProperty("content");
                var result = new ConversationPart.ToolResultPart(
                    ConversationText.FromOwned(callId),
                    contentParts)
                {
                    ContentText = contentNode is { Kind: JsonRewriteNodeKind.StringValue } stringNode
                        ? ConversationText.FromOwned(stringNode.TryGetString(out string? text) ? text ?? string.Empty : string.Empty)
                        : null,
                };
                turns.Add(new ConversationTurn(ConversationRole.Tool, [result]));
                continue;
            }

            ConversationRole conversationRole = role switch
            {
                "system" => ConversationRole.System,
                "developer" => ConversationRole.Developer,
                "assistant" => ConversationRole.Assistant,
                _ => ConversationRole.User,
            };
            var parts = new List<ConversationPart>(contentParts);
            if (role == "assistant" && hasToolCalls && toolCallsNode is { Kind: JsonRewriteNodeKind.Array } calls)
            {
                for (int callIndex = 0; callIndex < calls.Elements!.Count; callIndex++)
                {
                    JsonRewriteNode call = calls.Elements[callIndex];
                    string callPath = $"{path}.tool_calls[{callIndex}]";
                    foreach (JsonRewriteProperty property in call.Properties!)
                    {
                        if (!KnownToolCallFields.Contains(property.Name))
                        {
                            AddExtension(extensions, callPath + "." + property.Name, property.Value);
                        }
                    }

                    JsonRewriteNode? function = call.FindProperty("function");
                    if (function is { Kind: JsonRewriteNodeKind.ObjectValue } functionObject)
                    {
                        foreach (JsonRewriteProperty property in functionObject.Properties!)
                        {
                            if (!KnownFunctionFields.Contains(property.Name))
                            {
                                AddExtension(extensions, callPath + ".function." + property.Name, property.Value);
                            }
                        }
                    }

                    string id = ReadString(call, "id") ?? string.Empty;
                    string name = function is { Kind: JsonRewriteNodeKind.ObjectValue } f
                        ? ReadString(f, "name") ?? string.Empty
                        : string.Empty;
                    string arguments = function is { Kind: JsonRewriteNodeKind.ObjectValue } g
                        ? ReadString(g, "arguments") ?? string.Empty
                        : string.Empty;
                    (ConversationJson argumentsJson, bool validObject) = ParseArguments(arguments);
                    hasInvalidToolArguments |= !validObject;
                    parts.Add(new ConversationPart.ToolCallPart(
                        ConversationText.FromOwned(id),
                        ConversationText.FromOwned(name),
                        argumentsJson)
                    {
                        ArgumentsText = ConversationText.FromOwned(arguments),
                    });
                }
            }

            if (role == "assistant" && functionCallObject && !hasToolCalls)
            {
                string id = pendingAssistantCalls.Count > 0 ? pendingAssistantCalls.Peek() : $"call_fn_{index}";
                string name = ReadString(functionCallNode!, "name") ?? string.Empty;
                string arguments = ReadString(functionCallNode!, "arguments") ?? "{}";
                (ConversationJson argumentsJson, bool validObject) = ParseArguments(arguments);
                hasInvalidToolArguments |= !validObject;
                parts.Add(new ConversationPart.ToolCallPart(
                    ConversationText.FromOwned(id),
                    ConversationText.FromOwned(name),
                    argumentsJson)
                {
                    ArgumentsText = ConversationText.FromOwned(arguments),
                });
            }

            bool contentIsString = message.FindProperty("content") is { Kind: JsonRewriteNodeKind.StringValue }
                && parts.All(static part => part is not ConversationPart.ToolCallPart);
            if (parts.Count > 0)
            {
                turns.Add(new ConversationTurn(conversationRole, [.. parts]) { ContentIsString = contentIsString });
            }
        }

        pendingAssistantCalls.Clear();
        remoteImages = foundImages;
        invalidToolArguments = hasInvalidToolArguments;
        return [.. turns];
    }

    private static ConversationPart[] DecodeContent(
        JsonRewriteNode? content,
        string messagePath,
        int messageIndex,
        List<string> effects,
        List<ConversationExtension> extensions,
        List<(int Message, int Content, string Url)> remoteImages)
    {
        _ = effects;
        if (content is null || content.Kind == JsonRewriteNodeKind.Null)
        {
            return [];
        }

        if (content.Kind == JsonRewriteNodeKind.StringValue)
        {
            string text = content.TryGetString(out string? value) ? value ?? string.Empty : string.Empty;
            return [new ConversationPart.TextPart(ConversationText.FromOwned(text))];
        }

        if (content.Kind != JsonRewriteNodeKind.Array)
        {
            return [];
        }

        var parts = new List<ConversationPart>(content.Elements!.Count);
        for (int partIndex = 0; partIndex < content.Elements.Count; partIndex++)
        {
            JsonRewriteNode part = content.Elements[partIndex];
            string partPath = $"{messagePath}.content[{partIndex}]";
            string type = ReadString(part, "type") ?? string.Empty;
            if (type == "text")
            {
                foreach (JsonRewriteProperty property in part.Properties!)
                {
                    if (property.Name is not ("type" or "text"))
                    {
                        AddExtension(extensions, partPath + "." + property.Name, property.Value);
                    }
                }

                string text = ReadString(part, "text") ?? string.Empty;
                parts.Add(new ConversationPart.TextPart(ConversationText.FromOwned(text)));
                continue;
            }

            if (type == "image_url")
            {
                foreach (JsonRewriteProperty property in part.Properties!)
                {
                    if (property.Name is not ("type" or "image_url"))
                    {
                        AddExtension(extensions, partPath + "." + property.Name, property.Value);
                    }
                }

                JsonRewriteNode? imageUrl = part.FindProperty("image_url");
                string url = string.Empty;
                ConversationText? detail = null;
                if (imageUrl is { Kind: JsonRewriteNodeKind.StringValue } urlNode)
                {
                    url = urlNode.TryGetString(out string? text) ? text ?? string.Empty : string.Empty;
                }
                else if (imageUrl is { Kind: JsonRewriteNodeKind.ObjectValue } objectNode)
                {
                    url = ReadString(objectNode, "url") ?? string.Empty;
                    detail = ReadText(objectNode, "detail");
                    foreach (JsonRewriteProperty property in objectNode.Properties!)
                    {
                        if (property.Name is not ("url" or "detail"))
                        {
                            AddExtension(extensions, partPath + ".image_url." + property.Name, property.Value);
                        }
                    }
                }

                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    remoteImages.Add((messageIndex, partIndex, url));
                    parts.Add(new ConversationPart.ImagePart(ConversationText.FromOwned(url), null, null, detail));
                }
                else if (TryParseDataUrl(url, out string mediaType, out string data))
                {
                    parts.Add(new ConversationPart.ImagePart(
                        null,
                        ConversationText.FromOwned(data),
                        ConversationText.FromOwned(mediaType),
                        detail));
                }
                else
                {
                    parts.Add(new ConversationPart.ImagePart(ConversationText.FromOwned(url), null, null, detail));
                }
            }
        }

        return [.. parts];
    }

    private static ConversationToolDeclaration[]? DecodeTools(
        JsonRewriteNode root,
        List<string> effects,
        List<ConversationExtension> extensions)
    {
        JsonRewriteNode? toolsNode = root.FindProperty("tools");
        if (toolsNode is { Kind: JsonRewriteNodeKind.Array } tools && tools.Elements!.Count > 0)
        {
            var result = new List<ConversationToolDeclaration>(tools.Elements.Count);
            for (int index = 0; index < tools.Elements.Count; index++)
            {
                JsonRewriteNode tool = tools.Elements[index];
                string path = $"tools[{index}]";
                foreach (JsonRewriteProperty property in tool.Properties!)
                {
                    if (property.Name is not ("type" or "function"))
                    {
                        AddExtension(extensions, path + "." + property.Name, property.Value);
                    }
                }

                JsonRewriteNode function = tool.FindProperty("function")!;
                foreach (JsonRewriteProperty property in function.Properties!)
                {
                    if (property.Name is not ("name" or "description" or "parameters" or "strict"))
                    {
                        AddExtension(extensions, path + ".function." + property.Name, property.Value);
                    }
                }

                ConversationText name = ReadText(function, "name") ?? default;
                ConversationText? description = ReadText(function, "description");
                ConversationJson parameters = function.FindProperty("parameters") is { Kind: JsonRewriteNodeKind.ObjectValue } schema
                    ? ConversationJson.FromOwned(schema.RawSpan().ToArray())
                    : ConversationJson.FromOwned("{\"type\":\"object\",\"properties\":{}}"u8.ToArray());
                bool? strict = ReadBoolean(function, "strict");
                result.Add(new ConversationToolDeclaration.FunctionTool(name, description, parameters, strict)
                {
                    StrictCarried = strict is not null,
                });
            }

            return [.. result];
        }

        JsonRewriteNode? functionsNode = root.FindProperty("functions");
        if (functionsNode is { Kind: JsonRewriteNodeKind.Array } functions && functions.Elements!.Count > 0)
        {
            effects.Add("deprecated_field_upgraded:functions");
            var result = new List<ConversationToolDeclaration>(functions.Elements.Count);
            for (int index = 0; index < functions.Elements.Count; index++)
            {
                JsonRewriteNode function = functions.Elements[index];
                foreach (JsonRewriteProperty property in function.Properties!)
                {
                    if (property.Name is not ("name" or "description" or "parameters"))
                    {
                        AddExtension(extensions, $"functions[{index}]." + property.Name, property.Value);
                    }
                }

                ConversationText name = ReadText(function, "name") ?? default;
                ConversationText? description = ReadText(function, "description");
                ConversationJson parameters = function.FindProperty("parameters") is { Kind: JsonRewriteNodeKind.ObjectValue } schema
                    ? ConversationJson.FromOwned(schema.RawSpan().ToArray())
                    : ConversationJson.FromOwned("{\"type\":\"object\",\"properties\":{}}"u8.ToArray());
                result.Add(new ConversationToolDeclaration.FunctionTool(name, description, parameters));
            }

            return [.. result];
        }

        return null;
    }

    private static (ConversationToolChoice? Choice, bool? Parallel) DecodeToolsAndChoice(
        JsonRewriteNode root,
        List<string> effects,
        List<ConversationExtension> extensions)
    {
        ConversationToolChoice? choice = null;
        JsonRewriteNode? choiceNode = root.FindProperty("tool_choice");
        if (choiceNode is { Kind: JsonRewriteNodeKind.StringValue } stringChoice)
        {
            choice = (stringChoice.TryGetString(out string? value) ? value : string.Empty) switch
            {
                "none" => new ConversationToolChoice(ConversationToolChoiceKind.None),
                "required" => new ConversationToolChoice(ConversationToolChoiceKind.Required),
                _ => new ConversationToolChoice(ConversationToolChoiceKind.Auto),
            };
        }
        else if (choiceNode is { Kind: JsonRewriteNodeKind.ObjectValue } objectChoice)
        {
            foreach (JsonRewriteProperty property in objectChoice.Properties!)
            {
                if (property.Name is not ("type" or "function"))
                {
                    AddExtension(extensions, "tool_choice." + property.Name, property.Value);
                }
            }

            JsonRewriteNode? function = objectChoice.FindProperty("function");
            if (function is { Kind: JsonRewriteNodeKind.ObjectValue } functionObject)
            {
                foreach (JsonRewriteProperty property in functionObject.Properties!)
                {
                    if (property.Name != "name")
                    {
                        AddExtension(extensions, "tool_choice.function." + property.Name, property.Value);
                    }
                }
            }

            choice = new ConversationToolChoice(
                ConversationToolChoiceKind.Named,
                ReadText(function ?? objectChoice, "name") ?? ReadText(objectChoice, "name"));
        }

        JsonRewriteNode? functionCallNode = root.FindProperty("function_call");
        bool functionCallPresent = functionCallNode is not null && functionCallNode.Kind != JsonRewriteNodeKind.Null;
        if (functionCallPresent)
        {
            effects.Add("deprecated_field_upgraded:function_call");
        }

        if (choice is null && functionCallPresent)
        {
            if (functionCallNode is { Kind: JsonRewriteNodeKind.StringValue } legacyString)
            {
                string value = legacyString.TryGetString(out string? text) ? text ?? string.Empty : string.Empty;
                choice = value switch
                {
                    "none" => new ConversationToolChoice(ConversationToolChoiceKind.None),
                    _ => new ConversationToolChoice(ConversationToolChoiceKind.Auto),
                };
            }
            else if (functionCallNode is { Kind: JsonRewriteNodeKind.ObjectValue } legacyObject)
            {
                choice = new ConversationToolChoice(
                    ConversationToolChoiceKind.Named,
                    ReadText(legacyObject, "name"));
            }
        }

        bool? parallel = ReadBoolean(root, "parallel_tool_calls");
        return (choice, parallel);
    }

    private static ConversationOutputFormat? DecodeOutputFormat(
        JsonRewriteNode root,
        List<string> effects,
        List<ConversationExtension> extensions)
    {
        _ = effects;
        JsonRewriteNode? node = root.FindProperty("response_format");
        if (node is null || node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return null;
        }

        string type = ReadString(node, "type") ?? string.Empty;
        foreach (JsonRewriteProperty property in node.Properties!)
        {
            if (property.Name is "type")
            {
                continue;
            }

            if (type == "json_schema" && property.Name == "json_schema")
            {
                continue;
            }

            AddExtension(extensions, "response_format." + property.Name, property.Value);
        }

        return type switch
        {
            "text" => new ConversationOutputFormat.TextFormat(),
            "json_object" => new ConversationOutputFormat.JsonObjectFormat(),
            "json_schema" => DecodeJsonSchema(node.FindProperty("json_schema"), extensions),
            _ => null,
        };
    }

    private static ConversationOutputFormat.JsonSchemaFormat? DecodeJsonSchema(
        JsonRewriteNode? node,
        List<ConversationExtension> extensions)
    {
        if (node is not { Kind: JsonRewriteNodeKind.ObjectValue } schemaNode)
        {
            return null;
        }

        foreach (JsonRewriteProperty property in schemaNode.Properties!)
        {
            if (property.Name is not ("name" or "schema" or "description" or "strict"))
            {
                AddExtension(extensions, "response_format.json_schema." + property.Name, property.Value);
            }
        }

        ConversationJson schema = schemaNode.FindProperty("schema") is { Kind: JsonRewriteNodeKind.ObjectValue } schemaObject
            ? ConversationJson.FromOwned(schemaObject.RawSpan().ToArray())
            : ConversationJson.FromOwned("{}"u8.ToArray());
        return new ConversationOutputFormat.JsonSchemaFormat(
            schema,
            ReadText(schemaNode, "name"),
            ReadText(schemaNode, "description"),
            ReadBoolean(schemaNode, "strict"));
    }

    private static (ConversationReasoningMode Mode, double? Budget) DecodeReasoning(JsonRewriteNode root)
    {
        double? budget = ReadNumber(root, "thinking_budget");
        return budget is > 0
            ? (ConversationReasoningMode.Enabled, budget)
            : (ConversationReasoningMode.Unspecified, budget);
    }

    private static bool DecodeStreamOptions(
        JsonRewriteNode root,
        List<string> effects,
        List<ConversationExtension> extensions)
    {
        JsonRewriteNode? node = root.FindProperty("stream_options");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return false;
        }

        effects.Add("lossy_field_ignored:stream_options");
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        foreach (JsonRewriteProperty property in node.Properties!)
        {
            if (property.Name != "include_usage")
            {
                AddExtension(extensions, "stream_options." + property.Name, property.Value);
            }
        }

        return ReadBoolean(node, "include_usage") == true;
    }

    private static List<string> ReadSampling(JsonRewriteNode root)
    {
        var effects = new List<string>();
        JsonRewriteNode? n = root.FindProperty("n");
        if (n is { Kind: JsonRewriteNodeKind.Number } && n.TryGetNumber(out double nValue))
        {
            if (nValue == 1)
            {
                effects.Add("lossy_field_ignored:n");
            }
            else
            {
                throw Reject("unsupported_n", "Chat n must be 1 for translated requests.");
            }
        }

        RejectNeutralOrNonzero(root, "frequency_penalty", effects);
        RejectNeutralOrNonzero(root, "presence_penalty", effects);

        JsonRewriteNode? logitBias = root.FindProperty("logit_bias");
        if (logitBias is { Kind: JsonRewriteNodeKind.ObjectValue } biasObject)
        {
            if (biasObject.Properties is null || biasObject.Properties.Count == 0)
            {
                effects.Add("lossy_field_ignored:logit_bias");
            }
            else
            {
                throw Reject("unsupported_sampling", "Chat logit_bias must be empty for translated requests.");
            }
        }

        if (ReadBoolean(root, "logprobs") is { } logprobs)
        {
            if (!logprobs)
            {
                effects.Add("lossy_field_ignored:logprobs");
            }
            else
            {
                throw Reject("unsupported_logprobs", "Chat logprobs are not supported for translated requests.");
            }
        }

        if (root.FindProperty("top_logprobs") is { Kind: JsonRewriteNodeKind.Number } topLogprobs
            && topLogprobs.TryGetNumber(out double topLogprobsValue))
        {
            if (topLogprobsValue == 0)
            {
                effects.Add("lossy_field_ignored:top_logprobs");
            }
            else
            {
                throw Reject("unsupported_logprobs", "Chat logprobs are not supported for translated requests.");
            }
        }

        if (root.FindProperty("seed") is not null && root.FindProperty("seed")!.Kind != JsonRewriteNodeKind.Null)
        {
            throw Reject("unsupported_seed", "Chat seed is not supported for translated requests.");
        }

        return effects;
    }

    private static void RejectNeutralOrNonzero(JsonRewriteNode root, string name, List<string> effects)
    {
        if (root.FindProperty(name) is not { Kind: JsonRewriteNodeKind.Number } node
            || !node.TryGetNumber(out double value))
        {
            return;
        }

        if (value == 0)
        {
            effects.Add("lossy_field_ignored:" + name);
            return;
        }

        throw Reject("unsupported_sampling", $"Chat {name} must be 0 for translated requests.");
    }

    private static ConversationText[]? DecodeStop(JsonRewriteNode root)
    {
        JsonRewriteNode? node = root.FindProperty("stop");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        if (node.Kind == JsonRewriteNodeKind.StringValue)
        {
            return [TextOf(node)];
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            return null;
        }

        var values = new List<ConversationText>(node.Elements!.Count);
        foreach (JsonRewriteNode element in node.Elements)
        {
            if (element.Kind == JsonRewriteNodeKind.StringValue)
            {
                values.Add(TextOf(element));
            }
        }

        return [.. values];
    }

    private static bool? DecodeStream(JsonRewriteNode root) => ReadBoolean(root, "stream");

    private static void ApplyTargetRejections(
        ConversationRequest request,
        UpstreamWire targetWire,
        List<string> effects,
        List<(int Message, int Content, string Url)> remoteImages,
        bool invalidToolArguments)
    {
        if (targetWire == UpstreamWire.CopilotResponses)
        {
            if (request.Generation.StopSequences is { Length: > 0 })
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.TranslationFailure,
                    400,
                    StopMessage,
                    Code: "unsupported_stop_sequences"));
            }

            if (remoteImages.Count > 0)
            {
                (int message, int content, _) = remoteImages[0];
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.InvalidRequest,
                    400,
                    RemoteImageMessage,
                    Param: $"messages[{message}].content[{content}].image_url",
                    Code: "unsupported_input_image_remote_url"));
            }
        }
        else if (targetWire == UpstreamWire.CopilotMessages)
        {
            if (remoteImages.Count > 0)
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.TranslationFailure,
                    400,
                    "Chat remote image URLs cannot be forwarded through the Messages execution path.",
                    Code: "unsupported_input_image"));
            }

            if (invalidToolArguments)
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.TranslationFailure,
                    400,
                    "Chat tool call arguments must be a JSON object string.",
                    Code: "unsupported_tool_arguments"));
            }
        }

        _ = effects;
    }

    private static (ConversationJson Json, bool ValidObject) ParseArguments(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return (default, false);
        }

        try
        {
            JsonRewriteParseResult parsed = JsonRewriteParser.Parse(
                Encoding.UTF8.GetBytes(arguments),
                rejectDuplicateKeys: false);
            if (parsed.Success && parsed.Root is { Kind: JsonRewriteNodeKind.ObjectValue } root)
            {
                return (ConversationJson.FromOwned(root.RawSpan().ToArray()), true);
            }
        }
        catch (JsonException)
        {
        }

        return (default, false);
    }

    private static (string? SafetyIdentifier, string? PromptCacheKey) ParseUserId(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return (null, null);
        }

        return (ParseAccountId(userId), ParseSessionId(userId));
    }

    private static string? ParseAccountId(string userId)
    {
        int start = userId.IndexOf("user_", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int valueStart = start + "user_".Length;
        int valueEnd = userId.IndexOf('_', valueStart);
        if (valueEnd <= valueStart
            || !userId.AsSpan(valueEnd).StartsWith("_account", StringComparison.Ordinal))
        {
            return null;
        }

        return userId[valueStart..valueEnd];
    }

    private static string? ParseSessionId(string userId)
    {
        int start = userId.IndexOf("_session_", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int valueStart = start + "_session_".Length;
        return userId.Length > valueStart ? userId[valueStart..] : null;
    }

    private static bool TryParseDataUrl(string url, out string mediaType, out string data)
    {
        mediaType = string.Empty;
        data = string.Empty;
        if (!url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int comma = url.IndexOf(',');
        if (comma <= "data:".Length)
        {
            return false;
        }

        string meta = url["data:".Length..comma];
        const string suffix = ";base64";
        if (!meta.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        mediaType = meta[..^suffix.Length];
        if (mediaType.Length == 0)
        {
            return false;
        }

        data = url[(comma + 1)..];
        return true;
    }

    private static ConversationClientContext BuildClientContext(CopilotRequestContext context, OpenAiChatRequestFacts facts)
    {
        CopilotRequestContext normalized = SubagentMarker.Apply(context, facts.Marker);
        return new ConversationClientContext
        {
            InteractionType = normalized.InteractionType,
            InteractionId = normalized.InteractionId,
            AgentTaskId = normalized.AgentTaskId,
            ParentAgentTaskId = normalized.ParentAgentTaskId,
            ClientSessionId = normalized.ClientSessionId,
            ClientMachineId = normalized.ClientMachineId,
            IsSubagent = facts.HasMarker,
        };
    }

    private static ProxyErrorException Reject(string code, string message) =>
        new(new ProxyError(ProxyErrorKind.TranslationFailure, 400, message, Code: code));

    private static void AddExtension(List<ConversationExtension> extensions, string path, JsonRewriteNode value) =>
        extensions.Add(new ConversationExtension(
            ClientProtocol.OpenAiChat,
            path,
            ConversationJson.FromOwned(value.RawSpan().ToArray())));

    private static ConversationText? ReadText(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.StringValue } value
            ? TextOf(value)
            : null;

    private static ConversationText TextOf(JsonRewriteNode node) =>
        ConversationText.FromOwned(node.TryGetString(out string? text) ? text ?? string.Empty : string.Empty);

    private static string? ReadString(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.StringValue } value
            && value.TryGetString(out string? text)
            ? text
            : null;

    private static double? ReadNumber(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.Number } value
            && value.TryGetNumber(out double number)
            && double.IsFinite(number)
            ? number
            : null;

    private static bool? ReadBoolean(JsonRewriteNode node, string name) =>
        node.FindProperty(name) switch
        {
            { Kind: JsonRewriteNodeKind.True } => true,
            { Kind: JsonRewriteNodeKind.False } => false,
            _ => null,
        };
}
