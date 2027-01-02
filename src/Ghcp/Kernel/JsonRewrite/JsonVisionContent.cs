using Ghcp.Kernel.JsonProbe;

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

    public static bool Contains(JsonProbeValue value)
    {
        foreach (JsonProbeValue element in value.Elements())
        {
            if (Contains(element))
            {
                return true;
            }
        }

        if (!value.IsObject)
        {
            return false;
        }

        JsonProbeValue type = value.Property("type"u8);
        return type.TextEquals("image"u8)
            || type.TextEquals("image_url"u8)
            || type.TextEquals("input_image"u8)
            || Contains(value.Property("content"u8));
    }

    public static bool IsVisionType(string? tag) => tag is "image" or "image_url" or "input_image";
}
