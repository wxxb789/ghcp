using System.Text;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>Parses paths such as `messages[*].content[0].text` and `tools[*].function.strict`.</summary>
public sealed class JsonPath
{
    private JsonPath(string text, JsonPathSegment[] segments)
    {
        Text = text;
        Segments = segments;
    }

    public static JsonPath Root { get; } = new(string.Empty, []);

    public string Text { get; }

    public JsonPathSegment[] Segments { get; }

    public static JsonPath Parse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
        {
            return Root;
        }

        var segments = new List<JsonPathSegment>();
        int index = 0;
        while (index < path.Length)
        {
            char current = path[index];
            if (current == '.')
            {
                index++;
                continue;
            }

            if (current == '[')
            {
                int close = path.IndexOf(']', index);
                if (close < 0)
                {
                    throw new FormatException("unterminated array segment in " + path);
                }

                string inner = path[(index + 1)..close];
                if (inner == "*")
                {
                    segments.Add(JsonPathSegment.ForWildcard());
                }
                else if (int.TryParse(inner, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int arrayIndex))
                {
                    segments.Add(JsonPathSegment.ForIndex(arrayIndex));
                }
                else
                {
                    throw new FormatException("invalid array segment in " + path);
                }

                index = close + 1;
                continue;
            }

            int end = index;
            while (end < path.Length && path[end] != '.' && path[end] != '[')
            {
                end++;
            }

            segments.Add(JsonPathSegment.ForProperty(path[index..end]));
            index = end;
        }

        return new JsonPath(path, [.. segments]);
    }

    /// <summary>A single root property taken literally, never parsed as path syntax.</summary>
    public static JsonPath FromRootProperty(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new JsonPath(name, [JsonPathSegment.ForProperty(name)]);
    }

    public static string Format(IReadOnlyList<JsonPathSegment> segments)
    {
        var builder = new StringBuilder();
        foreach (JsonPathSegment segment in segments)
        {
            if (segment.IsArray)
            {
                builder.Append(segment.Format());
            }
            else
            {
                if (builder.Length > 0)
                {
                    builder.Append('.');
                }

                builder.Append(segment.Property);
            }
        }

        return builder.ToString();
    }
}
