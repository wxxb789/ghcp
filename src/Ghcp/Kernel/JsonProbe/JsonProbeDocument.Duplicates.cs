using System.Buffers;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Kernel.JsonProbe;

/// <summary>Duplicate detection by decoded name (UTF-16 ordinal equality), without materializing any name.</summary>
internal sealed partial class JsonProbeDocument
{
    private const int LinearScanProperties = 16;

    private bool HasDuplicateName(int container)
    {
        int count = _tokens[container].Count;
        if (count < 2)
        {
            return false;
        }

        if (count > LinearScanProperties)
        {
            return HasDuplicateHashedName(container, count);
        }

        Span<int> names = stackalloc int[LinearScanProperties];
        int name = container + 1;
        for (int index = 0; index < count; index++)
        {
            for (int earlier = 0; earlier < index; earlier++)
            {
                if (SameText(names[earlier], name))
                {
                    return true;
                }
            }

            names[index] = name;
            name = _tokens[name + 1].Next;
        }

        return false;
    }

    // A large object (a tool schema) sorts name hashes so the check stays near linear.
    private bool HasDuplicateHashedName(int container, int count)
    {
        (int Hash, int Name)[] names = ArrayPool<(int Hash, int Name)>.Shared.Rent(count);
        try
        {
            int name = container + 1;
            for (int index = 0; index < count; index++)
            {
                names[index] = (Hash(name), name);
                name = _tokens[name + 1].Next;
            }

            Span<(int Hash, int Name)> sorted = names.AsSpan(0, count);
            sorted.Sort();
            for (int index = 1; index < count; index++)
            {
                for (int earlier = index - 1; earlier >= 0 && sorted[earlier].Hash == sorted[index].Hash; earlier--)
                {
                    if (SameText(sorted[earlier].Name, sorted[index].Name))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        finally
        {
            ArrayPool<(int Hash, int Name)>.Shared.Return(names);
        }
    }

    private int Hash(int name)
    {
        var hash = new HashCode();
        ReadOnlySpan<byte> content = Raw(name)[1..^1];
        if (!_tokens[name].Escaped)
        {
            hash.AddBytes(content);
            return hash.ToHashCode();
        }

        byte[] decoded = ArrayPool<byte>.Shared.Rent(content.Length);
        hash.AddBytes(decoded.AsSpan(0, JsonStringProbe.Unescape(content, decoded)));
        ArrayPool<byte>.Shared.Return(decoded, clearArray: true);
        return hash.ToHashCode();
    }

    /// <summary>Whether the two string or name tokens decode to the same text.</summary>
    internal bool SameText(int left, int right)
    {
        ReadOnlySpan<byte> leftContent = Raw(left)[1..^1];
        ReadOnlySpan<byte> rightContent = Raw(right)[1..^1];
        if (!_tokens[left].Escaped && !_tokens[right].Escaped)
        {
            return leftContent.SequenceEqual(rightContent);
        }

        byte[] decoded = ArrayPool<byte>.Shared.Rent(leftContent.Length + rightContent.Length);
        int leftLength = JsonStringProbe.Unescape(leftContent, decoded);
        int rightLength = JsonStringProbe.Unescape(rightContent, decoded.AsSpan(leftLength));
        bool same = decoded.AsSpan(0, leftLength).SequenceEqual(decoded.AsSpan(leftLength, rightLength));
        ArrayPool<byte>.Shared.Return(decoded, clearArray: true);
        return same;
    }
}
