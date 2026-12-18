namespace Ghcp.Kernel.JsonRewrite;

internal static class JsonRewriteMessagesPredicates
{
    private const string PlaceholderThinking = "Thinking...";
    private const string CompactionPrefix = "cm1#";

    public static bool IsPlaceholderThinking(JsonRewriteNode element)
    {
        if (element.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? type = element.FindProperty("type");
        if (type is null || !type.TryGetString(out string? typeText) || !string.Equals(typeText, "thinking", StringComparison.Ordinal))
        {
            return false;
        }

        bool hasThinking = element.FindProperty("thinking") is { Kind: JsonRewriteNodeKind.StringValue } thinkingNode
            && thinkingNode.TryGetString(out string? thinking)
            && !string.IsNullOrEmpty(thinking)
            && !string.Equals(thinking, PlaceholderThinking, StringComparison.Ordinal);

        bool hasSignature = element.FindProperty("signature") is { Kind: JsonRewriteNodeKind.StringValue } signatureNode
            && signatureNode.TryGetString(out string? signature)
            && !string.IsNullOrEmpty(signature)
            && !signature.Contains('@', StringComparison.Ordinal)
            && !signature.StartsWith(CompactionPrefix, StringComparison.Ordinal);

        return !(hasThinking && hasSignature);
    }

    public static bool HasCacheControlExtraKeys(JsonRewriteNode node) =>
        node.Kind switch
        {
            JsonRewriteNodeKind.ObjectValue => HasPropertyOtherThanType(node),
            JsonRewriteNodeKind.Array => node.Elements!.Count > 0,
            _ => false,
        };

    private static bool HasPropertyOtherThanType(JsonRewriteNode node)
    {
        foreach (JsonRewriteProperty property in node.Properties!)
        {
            if (!string.Equals(property.Name, "type", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
