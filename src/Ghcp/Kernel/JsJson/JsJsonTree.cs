using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Ghcp.Kernel.JsJson;

/// <summary>
/// Compact source-offset tree: collect each value once, then emit in JS property order. Keeping
/// offsets rather than separately serialized subtrees avoids copying at each nesting depth.
/// </summary>
internal readonly ref struct JsJsonTree
{
    private readonly ReadOnlySpan<byte> _source;
    private readonly List<JsJsonNode> _nodes;

    internal JsJsonTree(ReadOnlySpan<byte> source)
    {
        _source = source;
        _nodes = [];
    }

    internal void Write(scoped ref Utf8JsonReader reader, IBufferWriter<byte> output)
    {
        int root = ReadNode(ref reader);
        WriteNode(output, root);
    }

    private int ReadNode(scoped ref Utf8JsonReader reader)
    {
        var node = new JsJsonNode(reader.TokenType, (int)reader.TokenStartIndex, (int)reader.BytesConsumed);
        int index = _nodes.Count;
        _nodes.Add(node);
        int first = node.Kind switch
        {
            JsonTokenType.StartArray => ReadArray(ref reader),
            JsonTokenType.StartObject => ReadObject(ref reader),
            _ => -1,
        };
        NodeAt(index).FirstChild = first;
        return index;
    }

    private int ReadArray(scoped ref Utf8JsonReader reader)
    {
        int first = -1;
        int last = -1;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            Append(ReadNode(ref reader), ref first, ref last);
        }

        return first;
    }

    private int ReadObject(scoped ref Utf8JsonReader reader)
    {
        int first = -1;
        int last = -1;
        Dictionary<string, int>? properties = null;
        List<(uint Key, int Node)>? indices = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string name = JsJsonString.Decode(ref reader);
            reader.Read();
            int index = ReadNode(ref reader);

            properties ??= new Dictionary<string, int>(StringComparer.Ordinal);
            ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(properties, name, out bool exists);
            if (exists)
            {
                // The last value wins but must not move this key's original enumeration slot.
                ref JsJsonNode original = ref NodeAt(slot);
                JsJsonNode replacement = NodeAt(index);
                replacement.Name = original.Name;
                replacement.Next = original.Next;
                original = replacement;
                continue;
            }

            slot = index;
            NodeAt(index).Name = name;
            if (TryArrayIndex(name, out uint key))
            {
                (indices ??= []).Add((key, index));
            }
            else
            {
                Append(index, ref first, ref last);
            }
        }

        if (indices is not null)
        {
            indices.Sort(static (left, right) => left.Key.CompareTo(right.Key));
            for (int i = indices.Count - 1; i >= 0; i--)
            {
                int index = indices[i].Node;
                NodeAt(index).Next = first;
                first = index;
            }
        }

        return first;
    }

    private void Append(int index, ref int first, ref int last)
    {
        if (last < 0)
        {
            first = index;
        }
        else
        {
            NodeAt(last).Next = index;
        }

        last = index;
    }

    private ref JsJsonNode NodeAt(int index) => ref CollectionsMarshal.AsSpan(_nodes)[index];

    private void WriteNode(IBufferWriter<byte> output, int index)
    {
        ref JsJsonNode node = ref NodeAt(index);
        bool isObject = node.Kind == JsonTokenType.StartObject;
        if (!isObject && node.Kind != JsonTokenType.StartArray)
        {
            JsJsonWriter.WriteScalar(output, node.Kind, _source[node.Start..node.End]);
            return;
        }

        output.Write(isObject ? "{"u8 : "["u8);
        int child = node.FirstChild;
        while (child >= 0)
        {
            ref JsJsonNode current = ref NodeAt(child);
            if (isObject)
            {
                JsJsonWriter.WriteString(output, current.Name!);
                output.Write(":"u8);
            }

            WriteNode(output, child);
            child = current.Next;
            if (child >= 0)
            {
                output.Write(","u8);
            }
        }

        output.Write(isObject ? "}"u8 : "]"u8);
    }

    private static bool TryArrayIndex(string name, out uint index)
    {
        index = 0;
        if (name.Length is 0 or > 10 || (name.Length > 1 && name[0] == '0'))
        {
            return false;
        }

        ulong value = 0;
        foreach (char c in name)
        {
            uint digit = (uint)(c - '0');
            if (digit > 9)
            {
                return false;
            }

            value = value * 10 + digit;
        }

        if (value >= uint.MaxValue)
        {
            return false;
        }

        index = (uint)value;
        return true;
    }

    private struct JsJsonNode(JsonTokenType kind, int start, int end)
    {
        internal readonly JsonTokenType Kind = kind;
        internal readonly int Start = start;
        internal readonly int End = end;
        internal int FirstChild = -1;
        internal int Next = -1;
        internal string? Name;
    }
}
