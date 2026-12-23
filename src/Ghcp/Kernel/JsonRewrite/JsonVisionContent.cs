namespace Ghcp.Kernel.JsonRewrite;

internal static class JsonVisionContent
{
    public static bool Contains(JsonRewriteNode? value)
    {
        if (value is { Kind: JsonRewriteNodeKind.Array })
        {
            foreach (JsonRewriteNode element in value.Elements!)
            {
                if (Contains(element))
                {
                    return true;
                }
            }
        }
        else if (value is { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            return (value.FindProperty("type") is { Kind: JsonRewriteNodeKind.StringValue } type
                    && type.TryGetString(out string? tag) && IsVisionType(tag))
                || Contains(value.FindProperty("content"));
        }

        return false;
    }

    public static bool IsVisionType(string? tag) => tag is "image" or "image_url" or "input_image";
}
