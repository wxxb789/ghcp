using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The four container shapes the rewrite vocabulary matrix is built in. A frame produces a document
/// whose innermost value is the placeholder <c>0</c>, the JSON path of that slot, and the number of
/// containers the slot is nested in; the leaf context a member needs replaces the placeholder.
/// </summary>
internal static class VocabularyFrame
{
    internal static readonly JsonReaderOptions DepthOptions = new() { MaxDepth = 66 };

    internal sealed record Frame(string Text, string Path, int Depth);

    internal static Frame Build(string shape, int depth)
    {
        var containers = new StringBuilder[depth];
        for (int level = 0; level < depth; level++)
        {
            containers[level] = IsObjectFrame(shape, level) ? new StringBuilder("{\"a\":") : new StringBuilder("[");
        }

        var json = new StringBuilder("0");
        for (int level = depth - 1; level >= 0; level--)
        {
            containers[level].Append(json);
            containers[level].Append(IsObjectFrame(shape, level) ? '}' : ']');
            json = containers[level];
        }

        var path = new StringBuilder();
        for (int level = 0; level < depth; level++)
        {
            if (IsObjectFrame(shape, level))
            {
                if (path.Length > 0)
                {
                    path.Append('.');
                }

                path.Append('a');
            }
            else
            {
                path.Append("[0]");
            }
        }

        return new Frame(json.ToString(), path.ToString(), depth);
    }

    internal static bool IsObjectFrame(string shape, int level) =>
        shape switch
        {
            "objects" => true,
            "arrays-of-arrays" => false,
            "alternating-object-first" => level % 2 == 0,
            "alternating-array-first" => level % 2 == 1,
            _ => throw new InvalidDataException($"unknown shape {shape}"),
        };

    /// <summary>The deepest <see cref="Utf8JsonReader.CurrentDepth"/> in the document.</summary>
    internal static int MaxDepth(string json)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), DepthOptions);
        int deepest = 0;
        while (reader.Read())
        {
            deepest = Math.Max(deepest, reader.CurrentDepth);
        }

        return deepest;
    }
}
