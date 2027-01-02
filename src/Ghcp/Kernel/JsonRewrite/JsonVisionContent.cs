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
            return (value.FindProperty("type") is { } type
                    && (type.TextEquals("image") || type.TextEquals("image_url") || type.TextEquals("input_image")))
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
}
