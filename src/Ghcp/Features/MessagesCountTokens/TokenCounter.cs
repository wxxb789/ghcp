using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.MessagesCountTokens;

/// <summary>
/// ghc-proxy's counting formula (`src/lib/tokenizer.ts` at `ee0b3d56`, plus the calibration of
/// `count-tokens-handler.ts:87-107`) applied to the encoded token-count Chat body. Every string enters the
/// encoder after the same JavaScript coercion the reference applies: four `JSON.stringify` sites go through
/// <see cref="JsJsonWriter"/>, and `String(item)` and `${paramType}` are ported by <see cref="JsToText"/>.
/// </summary>
public static class TokenCounter
{
    private const int TokensPerMessage = 3;
    private const int TokensPerName = 1;
    private const int ReplyPrimingTokens = 3;
    private const int LowDetailImageTokens = 85;
    private const int DataUrlImageTokens = 1_000;
    private const int PropertyInitOverhead = 3;
    private const int PropertyKeyOverhead = 3;
    private const int EnumOverhead = -3;
    private const int EnumItemCost = 3;
    private const int FunctionEndOverhead = 12;
    private const int DefaultFunctionInitOverhead = 7;
    private const int LegacyFunctionInitOverhead = 10;

    private static readonly TokenizerBackend O200kBackend = new(TokenizerEncoding.O200kBase);
    private static readonly TokenizerBackend Cl100kBackend = new(TokenizerEncoding.Cl100kBase);

    /// <summary>Catalog `capabilities.tokenizer` to the encoder actually available here (contract section C).</summary>
    public static (TokenizerEncoding Encoding, bool Recorded) SelectEncoding(string? requested) => requested switch
    {
        "cl100k_base" => (TokenizerEncoding.Cl100kBase, false),
        // The three encodings ghc-proxy bundles that ghcp does not count with o200k and record the delta.
        "p50k_base" or "p50k_edit" or "r50k_base" => (TokenizerEncoding.O200kBase, true),
        _ => (TokenizerEncoding.O200kBase, false),
    };

    public static TokenCountResult Count(TokenCountParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(parameters.RequestedModel);

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(parameters.ChatBody, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            throw new ProxyErrorException(ProxyError.Internal("the token-count payload is not valid JSON"));
        }

        JsonRewriteNode root = parsed.Root!;
        (TokenizerEncoding encoding, bool recorded) = SelectEncoding(parameters.RequestedEncoding);
        TokenizerBackend encoder = encoding == TokenizerEncoding.Cl100kBase ? Cl100kBackend : O200kBackend;
        int functionInitOverhead = StringOf(root.FindProperty("model")) is "gpt-3.5-turbo" or "gpt-4"
            ? LegacyFunctionInitOverhead
            : DefaultFunctionInitOverhead;

        long inputTokens = 0;
        long outputTokens = 0;
        int inputMessages = 0;
        int outputMessages = 0;
        if (root.FindProperty("messages") is { Kind: JsonRewriteNodeKind.Array, Elements: { } messages })
        {
            foreach (JsonRewriteNode message in messages)
            {
                int tokens = MessageTokens(message, encoder, functionInitOverhead);
                if (StringOf(message.FindProperty("role")) == "assistant")
                {
                    outputTokens += tokens;
                    outputMessages++;
                }
                else
                {
                    inputTokens += tokens;
                    inputMessages++;
                }
            }
        }

        if (inputMessages > 0)
        {
            inputTokens += ReplyPrimingTokens;
        }

        if (outputMessages > 0)
        {
            outputTokens += ReplyPrimingTokens;
        }

        if (root.FindProperty("tools") is { Kind: JsonRewriteNodeKind.Array, Elements: { } tools } && tools.Count > 0)
        {
            inputTokens += ToolsTokens(tools, encoder, functionInitOverhead);
        }

        if (parameters.UncalibratedBuiltinTools.Length > 0)
        {
            inputTokens += encoder.Count(StringifyArray(parameters.UncalibratedBuiltinTools));
        }

        TokenCountFamily family = TokenCountFamilyTable.Infer(parameters.RequestedModel);
        if (parameters.FunctionToolNames.Length > 0 && !SuppressesToolOverhead(parameters))
        {
            inputTokens += TokenCountFamilyTable.ToolOverhead(family);
        }

        double scaled = Math.Floor(((inputTokens + outputTokens) * TokenCountFamilyTable.Factor(family)) + 0.5);
        long total = (long)scaled + parameters.CalibratedBuiltinTokens;

        return new TokenCountResult(
            inputTokens,
            outputTokens,
            parameters.CalibratedBuiltinTokens,
            encoding,
            parameters.RequestedEncoding is null ? null : MapRequested(parameters.RequestedEncoding),
            family,
            recorded ? ["tokenizer"] : [])
        {
            TotalTokens = total,
        };
    }

    private static TokenizerEncoding? MapRequested(string encoding) => encoding switch
    {
        "cl100k_base" => TokenizerEncoding.Cl100kBase,
        "o200k_base" or "p50k_base" or "p50k_edit" or "r50k_base" => TokenizerEncoding.O200kBase,
        _ => null,
    };

    private static bool SuppressesToolOverhead(TokenCountParameters parameters)
    {
        if (parameters.AnthropicBeta?.StartsWith("claude-code", StringComparison.Ordinal) != true)
        {
            return false;
        }

        foreach (string name in parameters.FunctionToolNames)
        {
            if (name.StartsWith("mcp__", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int MessageTokens(JsonRewriteNode message, TokenizerBackend encoder, int functionInitOverhead)
    {
        int tokens = TokensPerMessage;
        foreach ((string name, JsonRewriteNode value) in Entries(message))
        {
            if (StringOf(value) is { } text)
            {
                tokens += encoder.Count(text);
            }

            switch (name)
            {
                case "name":
                    tokens += TokensPerName;
                    break;
                case "tool_calls" when value.Kind == JsonRewriteNodeKind.Array:
                    tokens += ToolCallsTokens(value.Elements!, encoder, functionInitOverhead);
                    break;
                case "content" when value.Kind == JsonRewriteNodeKind.Array:
                    tokens += ContentPartsTokens(value.Elements!, encoder);
                    break;
            }
        }

        return tokens;
    }

    private static int ToolCallsTokens(
        IReadOnlyList<JsonRewriteNode> calls,
        TokenizerBackend encoder,
        int functionInitOverhead)
    {
        int tokens = 0;
        foreach (JsonRewriteNode call in calls)
        {
            tokens += functionInitOverhead;
            tokens += encoder.Count(JsJsonWriter.Stringify(call.RawSpan().Span));
        }

        return tokens + FunctionEndOverhead;
    }

    private static int ContentPartsTokens(IReadOnlyList<JsonRewriteNode> parts, TokenizerBackend encoder)
    {
        int tokens = 0;
        foreach (JsonRewriteNode part in parts)
        {
            if (part.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            if (StringOf(part.FindProperty("type")) == "image_url")
            {
                tokens += ImageTokens(part.FindProperty("image_url"), encoder);
            }
            else if (StringOf(part.FindProperty("text")) is { Length: > 0 } text)
            {
                tokens += encoder.Count(text);
            }
        }

        return tokens;
    }

    private static int ImageTokens(JsonRewriteNode? image, TokenizerBackend encoder)
    {
        if (image is not { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            return 0;
        }

        string url = StringOf(image.FindProperty("url")) ?? string.Empty;
        if (url.StartsWith("data:", StringComparison.Ordinal))
        {
            return StringOf(image.FindProperty("detail")) == "low" ? LowDetailImageTokens : DataUrlImageTokens;
        }

        return encoder.Count(url) + LowDetailImageTokens;
    }

    private static int ToolsTokens(
        IReadOnlyList<JsonRewriteNode> tools,
        TokenizerBackend encoder,
        int functionInitOverhead)
    {
        int tokens = 0;
        foreach (JsonRewriteNode tool in tools)
        {
            tokens += functionInitOverhead;
            JsonRewriteNode? function = tool.FindProperty("function");
            string name = StringOf(function?.FindProperty("name")) ?? "undefined";
            string description = TrimTrailingPeriod(StringOf(function?.FindProperty("description")) ?? string.Empty);
            tokens += encoder.Count($"{name}:{description}");
            if (function?.FindProperty("parameters") is { Kind: JsonRewriteNodeKind.ObjectValue or JsonRewriteNodeKind.Array } parameters)
            {
                tokens += ParametersTokens(parameters, encoder);
            }
        }

        return tokens + FunctionEndOverhead;
    }

    private static int ParametersTokens(JsonRewriteNode parameters, TokenizerBackend encoder)
    {
        int tokens = 0;
        foreach ((string name, JsonRewriteNode value) in Entries(parameters))
        {
            if (name == "properties")
            {
                List<(string, JsonRewriteNode)> properties = [.. Entries(value)];
                if (properties.Count > 0)
                {
                    tokens += PropertyInitOverhead;
                    foreach ((string key, JsonRewriteNode property) in properties)
                    {
                        tokens += ParameterTokens(key, property, encoder);
                    }
                }
            }
            else
            {
                string text = StringOf(value) ?? Stringify(value);
                tokens += encoder.Count($"{name}:{text}");
            }
        }

        return tokens;
    }

    private static int ParameterTokens(string key, JsonRewriteNode property, TokenizerBackend encoder)
    {
        int tokens = PropertyKeyOverhead;
        if (property.Kind is not (JsonRewriteNodeKind.ObjectValue or JsonRewriteNodeKind.Array))
        {
            return tokens;
        }

        string type = JsTruthy(property.FindProperty("type")) ? JsToText(property.FindProperty("type")) : "string";
        string description = StringOf(property.FindProperty("description")) ?? string.Empty;
        if (property.FindProperty("enum") is { Kind: JsonRewriteNodeKind.Array, Elements: { } values })
        {
            tokens += EnumOverhead;
            foreach (JsonRewriteNode item in values)
            {
                tokens += EnumItemCost;
                tokens += encoder.Count(JsToText(item));
            }
        }

        tokens += encoder.Count($"{key}:{type}:{TrimTrailingPeriod(description)}");
        foreach ((string name, JsonRewriteNode value) in Entries(property))
        {
            if (name is "type" or "description" or "enum")
            {
                continue;
            }

            string text = StringOf(value) ?? Stringify(value);
            tokens += encoder.Count($"{name}:{text}");
        }

        return tokens;
    }

    private static string TrimTrailingPeriod(string value) =>
        value.EndsWith('.') ? value[..^1] : value;

    /// <summary>`Object.entries` for an object, an array, or a string (whose indices are its characters).</summary>
    private static IEnumerable<(string Name, JsonRewriteNode Value)> Entries(JsonRewriteNode node)
    {
        switch (node.Kind)
        {
            case JsonRewriteNodeKind.ObjectValue when node.Properties is { } properties:
                foreach (JsonRewriteProperty property in properties)
                {
                    yield return (property.Name, property.Value);
                }

                break;
            case JsonRewriteNodeKind.Array when node.Elements is { } elements:
                for (int index = 0; index < elements.Count; index++)
                {
                    yield return (index.ToString(System.Globalization.CultureInfo.InvariantCulture), elements[index]);
                }

                break;
            case JsonRewriteNodeKind.StringValue when node.TryGetString(out string? text) && text is not null:
                for (int index = 0; index < text.Length; index++)
                {
                    yield return (index.ToString(System.Globalization.CultureInfo.InvariantCulture), JsonRewriteNode.NewString(text[index].ToString()));
                }

                break;
        }
    }

    private static string? StringOf(JsonRewriteNode? node) =>
        node is not null && node.TryGetString(out string? text) ? text : null;

    /// <summary>JavaScript `JSON.stringify(value)` over a node's own bytes.</summary>
    private static string Stringify(JsonRewriteNode node) => JsJsonWriter.Stringify(node.RawSpan().Span);

    /// <summary>JavaScript `JSON.stringify(array)`: the canonical form of the class's raw elements.</summary>
    private static string StringifyArray(ReadOnlyMemory<byte>[] elements)
    {
        var text = new System.Text.StringBuilder("[");
        for (int index = 0; index < elements.Length; index++)
        {
            if (index > 0)
            {
                text.Append(',');
            }

            text.Append(JsJsonWriter.Stringify(elements[index].Span));
        }

        return text.Append(']').ToString();
    }

    /// <summary>JavaScript truthiness of a JSON value.</summary>
    private static bool JsTruthy(JsonRewriteNode? node) => node switch
    {
        null => false,
        { Kind: JsonRewriteNodeKind.Null or JsonRewriteNodeKind.False } => false,
        { Kind: JsonRewriteNodeKind.Number } => node.TryGetNumber(out double number) && number != 0 && !double.IsNaN(number),
        { Kind: JsonRewriteNodeKind.StringValue } => node.TryGetString(out string? text) && !string.IsNullOrEmpty(text),
        _ => true,
    };

    /// <summary>JavaScript `String(value)`.</summary>
    private static string JsToText(JsonRewriteNode? node)
    {
        switch (node?.Kind)
        {
            case JsonRewriteNodeKind.StringValue:
                return node.TryGetString(out string? text) ? text ?? string.Empty : string.Empty;
            case JsonRewriteNodeKind.Number:
                return node.TryGetNumber(out double number) ? JsNumberText.Format(number) : string.Empty;
            case JsonRewriteNodeKind.True:
                return "true";
            case JsonRewriteNodeKind.False:
                return "false";
            case JsonRewriteNodeKind.Null:
                return "null";
            case JsonRewriteNodeKind.Array:
                var parts = new System.Text.StringBuilder();
                if (node.Elements is { } elements)
                {
                    for (int index = 0; index < elements.Count; index++)
                    {
                        if (index > 0)
                        {
                            parts.Append(',');
                        }

                        JsonRewriteNode? element = elements[index];
                        parts.Append(element is null || element.Kind == JsonRewriteNodeKind.Null
                            ? string.Empty
                            : JsToText(element));
                    }
                }

                return parts.ToString();
            case JsonRewriteNodeKind.ObjectValue:
                return "[object Object]";
            default:
                return "undefined";
        }
    }
}
