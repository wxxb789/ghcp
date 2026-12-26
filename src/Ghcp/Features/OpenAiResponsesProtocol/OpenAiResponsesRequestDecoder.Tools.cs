using System.Text;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public static partial class OpenAiResponsesRequestDecoder
{
    private const string ApplyPatchLarkGrammar = """
        start: begin_patch hunk+ end_patch
        begin_patch: "*** Begin Patch" LF
        end_patch: "*** End Patch" LF?

        hunk: add_hunk | delete_hunk | update_hunk
        add_hunk: "*** Add File: " filename LF add_line+
        delete_hunk: "*** Delete File: " filename LF
        update_hunk: "*** Update File: " filename LF change_move? change?

        filename: /(.+)/
        add_line: "+" /(.*)/ LF -> line

        change_move: "*** Move to: " filename LF
        change: (change_context | change_line)+ eof_line?
        change_context: ("@@" | "@@ " /(.+)/) LF
        change_line: ("+" | "-" | " ") /(.*)/ LF
        eof_line: "*** End of File" LF

        %import common.LF

        """;

    private static readonly byte[] DefaultFunctionParameters =
        Encoding.UTF8.GetBytes("""{"type":"object","properties":{}}""");

    private static readonly byte[] CustomParameters =
        Encoding.UTF8.GetBytes("""{"type":"object","properties":{"input":{"type":"string"}},"required":["input"]}""");

    private static readonly HashSet<string> FunctionToolKeys = new(StringComparer.Ordinal)
    {
        "type", "name", "description", "parameters", "strict", "namespace",
    };

    private static readonly HashSet<string> CustomToolKeys = new(StringComparer.Ordinal)
    {
        "type", "name", "description", "format", "namespace",
    };

    private static readonly HashSet<string> ToolChoiceKeys = new(StringComparer.Ordinal)
    {
        "type", "name", "namespace", "mode", "tools",
    };

    private static readonly HashSet<string> AllowedToolKeys = new(StringComparer.Ordinal)
    {
        "type", "name", "namespace",
    };

    private static readonly HashSet<string> GrammarKeys = new(StringComparer.Ordinal)
    {
        "type", "syntax", "definition",
    };

    internal sealed class ToolDescriptor
    {
        public required string Key { get; init; }

        public required bool Custom { get; init; }

        public required string Name { get; init; }

        public string? Namespace { get; init; }

        public string? Description { get; init; }

        public required byte[] Parameters { get; init; }

        public bool? Strict { get; init; }

        public required bool Current { get; init; }
    }

    internal sealed class ParsedTools
    {
        public List<ToolDescriptor> Ordered { get; } = [];

        public Dictionary<string, ToolDescriptor> ByKey { get; } = new(StringComparer.Ordinal);
    }

    internal sealed class AliasRegistry
    {
        private readonly Dictionary<string, string> _aliases;
        private readonly List<KeyValuePair<string, ToolDescriptor>> _ordered;

        public AliasRegistry(Dictionary<string, string> aliases, List<KeyValuePair<string, ToolDescriptor>> ordered)
        {
            _aliases = aliases;
            _ordered = ordered;
        }

        public string AliasFor(string key) =>
            _aliases.TryGetValue(key, out string? alias)
                ? alias
                : throw TranslationFail("invalid_tool_alias", $"No Chat alias was allocated for tool key {key}.");

        public IReadOnlyList<KeyValuePair<string, ToolDescriptor>> Entries() => _ordered;
    }

    internal readonly record struct ToolChoiceResult(ConversationToolChoice? Choice, HashSet<string>? AllowedKeys);

    private readonly record struct DeclaredToolResult(ParsedTools Tools, ToolChoiceResult Choice);

    private static string ToolKey(bool custom, string name, string? ns) =>
        $"{(custom ? "custom" : "function")}\0{ns ?? string.Empty}\0{name}";

    private static string StableHash(string value)
    {
        uint hash = 2166136261;
        foreach (char unit in value)
        {
            hash ^= unit;
            hash = unchecked(hash * 16777619);
        }

        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        Span<char> buffer = stackalloc char[7];
        int length = 0;
        do
        {
            buffer[length++] = digits[(int)(hash % 36)];
            hash /= 36;
        }
        while (hash > 0);

        Span<char> reversed = stackalloc char[length];
        for (int index = 0; index < length; index++)
        {
            reversed[index] = buffer[length - 1 - index];
        }

        return new string(reversed);
    }

    private static string SanitizeAliasPart(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char unit in value)
        {
            bool word = unit is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' || unit == '-';
            builder.Append(word ? unit : '_');
        }

        return builder.Length == 0 ? "tool" : builder.ToString();
    }

    private static string AliasCandidate(ToolDescriptor descriptor)
    {
        string name = SanitizeAliasPart(descriptor.Name);
        return descriptor.Namespace is { } ns ? $"{SanitizeAliasPart(ns)}__{name}" : name;
    }

    private static string BoundedAlias(ToolDescriptor descriptor, string candidate)
    {
        string suffix = "_" + StableHash(descriptor.Key);
        if (candidate.Length + suffix.Length <= 64)
        {
            return candidate + suffix;
        }

        return candidate[..(64 - suffix.Length)] + suffix;
    }

    private static AliasRegistry CreateAliasRegistry(Dictionary<string, ToolDescriptor> descriptors)
    {
        var ordered = descriptors.Select(static pair => pair).ToList();
        ordered.Sort(static (left, right) => string.CompareOrdinal(left.Key, right.Key));
        var candidateCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach ((string _, ToolDescriptor descriptor) in ordered)
        {
            string candidate = AliasCandidate(descriptor);
            candidateCounts[candidate] = candidateCounts.TryGetValue(candidate, out int count) ? count + 1 : 1;
        }

        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string key, ToolDescriptor descriptor) in ordered)
        {
            string candidate = AliasCandidate(descriptor);
            string alias = candidate.Length <= 64 && candidateCounts[candidate] == 1
                ? candidate
                : BoundedAlias(descriptor, candidate);
            int collision = 0;
            while (used.Contains(alias))
            {
                collision++;
                string suffix = "_" + StableHash($"{descriptor.Key}:{collision}");
                alias = candidate[..Math.Max(1, 64 - suffix.Length)] + suffix;
            }

            used.Add(alias);
            aliases[key] = alias;
        }

        return new AliasRegistry(aliases, ordered);
    }

    private static byte[] ParseToolParameters(JsonRewriteNode? value, string path)
    {
        if (value is null || value.Kind == JsonRewriteNodeKind.Null)
        {
            return DefaultFunctionParameters;
        }

        if (value.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw TranslationFail("invalid_tool_schema", $"{path} must be a JSON object.");
        }

        return value.RawSpan().ToArray();
    }

    private static ParsedTools ParseToolDeclarations(
        JsonRewriteNode root,
        ModelProfile model,
        string modelId,
        bool allowApplyPatchGrammar,
        List<string> effects,
        OpenAiResponsesTranslationTarget target)
    {
        var result = new ParsedTools();
        JsonRewriteNode? tools = root.FindProperty("tools");
        if (tools is not { Kind: JsonRewriteNodeKind.Array })
        {
            return result;
        }

        for (int index = 0; index < tools.Elements!.Count; index++)
        {
            JsonRewriteNode rawTool = tools.Elements[index];
            string path = $"tools[{index}]";
            if (rawTool.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw TranslationFail("invalid_tool_schema", $"{path} must be an object.");
            }

            string type = RequiredString(rawTool.FindProperty("type"), $"{path}.type");
            ToolDescriptor descriptor;
            if (type == "function")
            {
                AssertKnownKeys(rawTool, FunctionToolKeys, path, target);
                string name = RequiredString(rawTool.FindProperty("name"), $"{path}.name");
                string? ns = OptionalString(rawTool.FindProperty("namespace"), $"{path}.namespace");
                string? description = null;
                JsonRewriteNode? descriptionNode = rawTool.FindProperty("description");
                if (descriptionNode is not null && descriptionNode.Kind != JsonRewriteNodeKind.Null)
                {
                    description = RequiredText(descriptionNode, $"{path}.description");
                }

                bool? strict = null;
                JsonRewriteNode? strictNode = rawTool.FindProperty("strict");
                if (strictNode is not null && strictNode.Kind != JsonRewriteNodeKind.Null)
                {
                    if (strictNode.Kind is not (JsonRewriteNodeKind.True or JsonRewriteNodeKind.False))
                    {
                        throw TranslationFail("invalid_tool_schema", $"{path}.strict must be boolean when provided.");
                    }

                    strict = strictNode.Kind == JsonRewriteNodeKind.True;
                }

                if (strict == true
                    && target != OpenAiResponsesTranslationTarget.Messages
                    && model.AdvertisesStructuredOutputs != true)
                {
                    throw TranslationFail(
                        "unsupported_structured_output",
                        $"{path}.strict=true cannot be preserved for model {modelId}.");
                }

                if (strict is null)
                {
                    effects.Add("lossy_function_tool_strict_omitted");
                }

                descriptor = new ToolDescriptor
                {
                    Key = ToolKey(false, name, ns),
                    Custom = false,
                    Name = name,
                    Namespace = ns,
                    Description = description,
                    Parameters = ParseToolParameters(rawTool.FindProperty("parameters"), $"{path}.parameters"),
                    Strict = strict,
                    Current = true,
                };
            }
            else if (type == "custom")
            {
                AssertKnownKeys(rawTool, CustomToolKeys, path, target);
                string name = RequiredString(rawTool.FindProperty("name"), $"{path}.name");
                string? ns = OptionalString(rawTool.FindProperty("namespace"), $"{path}.namespace");
                string? description = null;
                JsonRewriteNode? descriptionNode = rawTool.FindProperty("description");
                if (descriptionNode is not null && descriptionNode.Kind != JsonRewriteNodeKind.Null)
                {
                    description = RequiredText(descriptionNode, $"{path}.description");
                }

                JsonRewriteNode? format = rawTool.FindProperty("format");
                if (format is not null && format.Kind != JsonRewriteNodeKind.Null)
                {
                    if (format.Kind != JsonRewriteNodeKind.ObjectValue)
                    {
                        throw TranslationFail("unsupported_apply_patch_grammar", $"{path}.format must be an object.");
                    }

                    string formatType = RequiredString(format.FindProperty("type"), $"{path}.format.type");
                    if (formatType == "text")
                    {
                        AssertKnownKeys(format, SimpleFormatKeys, $"{path}.format", target);
                    }
                    else
                    {
                        AssertKnownKeys(format, GrammarKeys, $"{path}.format", target);
                        string syntax = RequiredString(format.FindProperty("syntax"), $"{path}.format.syntax");
                        string definition = RequiredString(format.FindProperty("definition"), $"{path}.format.definition");
                        if (name != "apply_patch" || syntax != "lark" || formatType != "grammar")
                        {
                            throw TranslationFail(
                                "unsupported_apply_patch_grammar",
                                target == OpenAiResponsesTranslationTarget.Messages
                                    ? $"Custom grammar for {name} cannot be represented by the Messages bridge."
                                    : $"Custom grammar for {name} cannot be represented by Chat Completions.");
                        }

                        if (!allowApplyPatchGrammar || definition != ApplyPatchLarkGrammar)
                        {
                            throw TranslationFail(
                                "unsupported_apply_patch_grammar",
                                "The apply_patch grammar is not in the pinned bridge allowlist or the shim is disabled.");
                        }

                        effects.Add("lossy_custom_tool_grammar");
                    }
                }

                descriptor = new ToolDescriptor
                {
                    Key = ToolKey(true, name, ns),
                    Custom = true,
                    Name = name,
                    Namespace = ns,
                    Description = description,
                    Parameters = CustomParameters,
                    Strict = null,
                    Current = true,
                };
            }
            else
            {
                throw TranslationFail(
                    "unsupported_hosted_tool",
                    target == OpenAiResponsesTranslationTarget.Messages
                        ? $"Tool type {type} cannot be executed through the Messages bridge."
                        : $"Tool type {type} cannot be executed through Chat Completions.");
            }

            if (result.ByKey.ContainsKey(descriptor.Key))
            {
                throw TranslationFail("duplicate_tool", $"Tool {descriptor.Name} is declared more than once.");
            }

            result.ByKey[descriptor.Key] = descriptor;
            result.Ordered.Add(descriptor);
        }

        return result;
    }

    private static ToolDescriptor ResolveToolDescriptor(
        string name,
        string? ns,
        bool? preferredCustom,
        Dictionary<string, ToolDescriptor> descriptors,
        bool currentOnly)
    {
        List<ToolDescriptor> candidates = descriptors.Values.Where(descriptor =>
                (!currentOnly || descriptor.Current)
                && descriptor.Name == name
                && (ns is null || descriptor.Namespace == ns)
                && (preferredCustom is null || descriptor.Custom == preferredCustom))
            .ToList();
        if (candidates.Count == 0)
        {
            throw TranslationFail(
                "unsupported_tool_choice",
                $"Tool choice {(ns is null ? string.Empty : ns + "::")}{name} is not declared.");
        }

        if (candidates.Count > 1)
        {
            throw TranslationFail(
                "unsupported_namespace",
                $"Tool choice {name} is ambiguous without a namespace.");
        }

        return candidates[0];
    }

    private static ToolDescriptor ResolveToolChoiceDescriptor(
        string name,
        string? ns,
        string type,
        Dictionary<string, ToolDescriptor> descriptors,
        bool allowApplyPatchGrammar)
    {
        if (type != "function" || name != "apply_patch" || !allowApplyPatchGrammar)
        {
            return ResolveToolDescriptor(name, ns, type == "custom", descriptors, currentOnly: true);
        }

        bool declaredFunction = descriptors.Values.Any(descriptor =>
            descriptor.Current
            && !descriptor.Custom
            && descriptor.Name == name
            && (ns is null || descriptor.Namespace == ns));
        return ResolveToolDescriptor(name, ns, !declaredFunction, descriptors, currentOnly: true);
    }

    private static ToolChoiceResult TranslateToolChoice(
        JsonRewriteNode? choice,
        Dictionary<string, ToolDescriptor> descriptors,
        AliasRegistry aliases,
        bool allowApplyPatchGrammar,
        OpenAiResponsesTranslationTarget target)
    {
        if (choice is null || choice.Kind == JsonRewriteNodeKind.Null)
        {
            return default;
        }

        if (choice.Kind == JsonRewriteNodeKind.StringValue)
        {
            string value = StringValue(choice) ?? string.Empty;
            if (value is "none" or "auto" or "required")
            {
                ConversationToolChoiceKind kind = value switch
                {
                    "none" => ConversationToolChoiceKind.None,
                    "auto" => ConversationToolChoiceKind.Auto,
                    _ => ConversationToolChoiceKind.Required,
                };
                return new ToolChoiceResult(new ConversationToolChoice(kind), null);
            }

            throw TranslationFail("unsupported_tool_choice", $"Tool choice {value} is not supported.");
        }

        if (choice.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw TranslationFail("unsupported_tool_choice", "tool_choice must be a supported string or object.");
        }

        AssertKnownKeys(choice, ToolChoiceKeys, "tool_choice", target);
        string type = RequiredString(choice.FindProperty("type"), "tool_choice.type");
        if (type is "function" or "custom")
        {
            AssertKnownKeys(choice, AllowedToolKeys, "tool_choice", target);
            string name = RequiredString(choice.FindProperty("name"), "tool_choice.name");
            string? ns = OptionalString(choice.FindProperty("namespace"), "tool_choice.namespace");
            ToolDescriptor descriptor = ResolveToolChoiceDescriptor(name, ns, type, descriptors, allowApplyPatchGrammar);
            return new ToolChoiceResult(
                new ConversationToolChoice(ConversationToolChoiceKind.Named, ConversationText.FromOwned(aliases.AliasFor(descriptor.Key))),
                null);
        }

        if (type == "allowed_tools")
        {
            AssertKnownKeys(choice, new HashSet<string>(StringComparer.Ordinal) { "type", "mode", "tools" }, "tool_choice", target);
            string mode = RequiredString(choice.FindProperty("mode"), "tool_choice.mode");
            if (mode is not ("auto" or "required"))
            {
                throw TranslationFail("unsupported_tool_choice", "allowed_tools.mode must be auto or required.");
            }

            JsonRewriteNode? tools = choice.FindProperty("tools");
            if (tools is not { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 })
            {
                throw TranslationFail(
                    "unsupported_tool_choice",
                    "allowed_tools.tools must contain at least one function or custom tool.");
            }

            var allowedKeys = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < tools.Elements!.Count; index++)
            {
                JsonRewriteNode rawAllowed = tools.Elements[index];
                string path = $"tool_choice.tools[{index}]";
                if (rawAllowed.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw TranslationFail("unsupported_tool_choice", $"{path} must be an object.");
                }

                AssertKnownKeys(rawAllowed, AllowedToolKeys, path, target);
                string allowedType = RequiredString(rawAllowed.FindProperty("type"), $"{path}.type");
                if (allowedType is not ("function" or "custom"))
                {
                    throw TranslationFail(
                        "unsupported_tool_choice",
                        $"allowed_tools cannot select hosted tool type {allowedType}.");
                }

                string allowedName = RequiredString(rawAllowed.FindProperty("name"), $"{path}.name");
                string? allowedNamespace = OptionalString(rawAllowed.FindProperty("namespace"), $"{path}.namespace");
                ToolDescriptor descriptor = ResolveToolChoiceDescriptor(
                    allowedName, allowedNamespace, allowedType, descriptors, allowApplyPatchGrammar);
                allowedKeys.Add(descriptor.Key);
            }

            return new ToolChoiceResult(
                new ConversationToolChoice(mode == "auto" ? ConversationToolChoiceKind.Auto : ConversationToolChoiceKind.Required),
                allowedKeys);
        }

        if (type == "apply_patch")
        {
            AssertKnownKeys(choice, new HashSet<string>(StringComparer.Ordinal) { "type" }, "tool_choice", target);
            if (!allowApplyPatchGrammar)
            {
                throw TranslationFail("unsupported_tool_choice", "tool_choice.apply_patch requires the function apply_patch shim.");
            }

            ToolDescriptor descriptor = ResolveToolDescriptor("apply_patch", null, preferredCustom: true, descriptors, currentOnly: true);
            return new ToolChoiceResult(
                new ConversationToolChoice(ConversationToolChoiceKind.Named, ConversationText.FromOwned(aliases.AliasFor(descriptor.Key))),
                null);
        }

        throw TranslationFail(
            "unsupported_tool_choice",
            target == OpenAiResponsesTranslationTarget.Messages
                ? $"Hosted tool choice {type} cannot be represented by the Messages bridge."
                : $"Hosted tool choice {type} cannot be represented by Chat Completions.");
    }

    private static ConversationToolDeclaration[] BuildConversationTools(
        List<ToolDescriptor> ordered,
        AliasRegistry aliases,
        HashSet<string>? allowedKeys)
    {
        var result = new List<ConversationToolDeclaration>();
        foreach (ToolDescriptor descriptor in ordered)
        {
            if (allowedKeys is not null && !allowedKeys.Contains(descriptor.Key))
            {
                continue;
            }

            result.Add(new ConversationToolDeclaration.FunctionTool(
                ConversationText.FromOwned(aliases.AliasFor(descriptor.Key)),
                descriptor.Description is null ? null : ConversationText.FromOwned(descriptor.Description),
                ConversationJson.FromOwned(descriptor.Parameters),
                descriptor.Strict)
            {
                StrictCarried = descriptor.Strict is not null,
            });
        }

        return [.. result];
    }

    private static Dictionary<string, OpenAiResponsesBridgeTool> BuildToolMap(
        List<ToolDescriptor> ordered,
        AliasRegistry aliases,
        HashSet<string>? allowedKeys)
    {
        var map = new Dictionary<string, OpenAiResponsesBridgeTool>(StringComparer.Ordinal);
        foreach ((string key, ToolDescriptor descriptor) in aliases.Entries())
        {
            if (!descriptor.Current || (allowedKeys is not null && !allowedKeys.Contains(key)))
            {
                continue;
            }

            map[aliases.AliasFor(key)] = new OpenAiResponsesBridgeTool(
                descriptor.Custom ? OpenAiResponsesBridgeToolKind.Custom : OpenAiResponsesBridgeToolKind.Function,
                descriptor.Name,
                descriptor.Namespace);
        }

        return map;
    }
}
