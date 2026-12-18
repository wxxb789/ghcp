using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>
/// The effective Chat tool declarations after op 0: current <c>tools</c> win when present and non-null;
/// otherwise non-null <c>functions</c> are the upgraded declarations. Shared by the fast scanner, the
/// detailed validator and <c>CopilotChatPatchPlan</c> so they never disagree about declared names.
/// </summary>
internal static class EffectiveToolDeclarations
{
    internal enum Source : byte
    {
        None,
        Tools,
        Functions,
    }

    public static Source Resolve(bool toolsNonNull, bool functionsNonNull) =>
        toolsNonNull ? Source.Tools : functionsNonNull ? Source.Functions : Source.None;

    public static Source Resolve(JsonRewriteNode? tools, JsonRewriteNode? functions) =>
        Resolve(
            tools is { Kind: not JsonRewriteNodeKind.Null },
            functions is { Kind: not JsonRewriteNodeKind.Null });

    public static bool Declares(
        Source source,
        IReadOnlyList<string>? toolNames,
        IReadOnlyList<string>? functionNames,
        string? name) =>
        source switch
        {
            Source.Tools => Contains(toolNames, name),
            Source.Functions => Contains(functionNames, name),
            _ => false,
        };

    public static bool Declares(
        Source source,
        JsonRewriteNode? tools,
        JsonRewriteNode? functions,
        string? name) =>
        source switch
        {
            Source.Tools => ToolListHasFunction(tools, name),
            Source.Functions => FunctionListHasFunction(functions, name),
            _ => false,
        };

    public static bool Declares(JsonRewriteNode root, string? name)
    {
        JsonRewriteNode? tools = root.FindProperty("tools");
        JsonRewriteNode? functions = root.FindProperty("functions");
        return Declares(Resolve(tools, functions), tools, functions, name);
    }

    private static bool Contains(IReadOnlyList<string>? names, string? name)
    {
        if (names is null || name is null)
        {
            return false;
        }

        for (int index = 0; index < names.Count; index++)
        {
            if (string.Equals(names[index], name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ToolListHasFunction(JsonRewriteNode? list, string? name)
    {
        if (list is null || list.Kind != JsonRewriteNodeKind.Array)
        {
            return false;
        }

        foreach (JsonRewriteNode tool in list.Elements!)
        {
            if (tool.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            JsonRewriteNode? nameNode = tool.FindProperty("function")?.FindProperty("name");
            if (Matches(nameNode, name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FunctionListHasFunction(JsonRewriteNode? list, string? name)
    {
        if (list is null || list.Kind != JsonRewriteNodeKind.Array)
        {
            return false;
        }

        foreach (JsonRewriteNode function in list.Elements!)
        {
            if (function.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            if (Matches(function.FindProperty("name"), name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Matches(JsonRewriteNode? nameNode, string? name) =>
        nameNode is { Kind: JsonRewriteNodeKind.StringValue }
        && nameNode.TryGetString(out string? candidate)
        && string.Equals(candidate, name, StringComparison.Ordinal);
}
