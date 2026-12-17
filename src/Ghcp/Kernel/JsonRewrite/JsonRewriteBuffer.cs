using System.Buffers;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>Pooled growable byte buffer for one rewritten request body. Body memory is valid until disposal.</summary>
public sealed class JsonRewriteBuffer : IBufferWriter<byte>, IDisposable
{
    private byte[]? _buffer;
    private int _written;

    public JsonRewriteBuffer(int initialCapacity = 1024)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(16, initialCapacity));
    }

    public ReadOnlyMemory<byte> WrittenMemory =>
        _buffer is { } buffer ? buffer.AsMemory(0, _written) : ReadOnlyMemory<byte>.Empty;

    public int WrittenCount => _written;

    public void Advance(int count)
    {
        if (count < 0 || _written + count > _buffer!.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        _written += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsMemory(_written);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsSpan(_written);
    }

    public void Clear() => _written = 0;

    public void Dispose()
    {
        if (_buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(_buffer, clearArray: false);
            _buffer = null;
        }
    }

    private void EnsureCapacity(int sizeHint)
    {
        int required = sizeHint <= 0 ? 1 : sizeHint;
        if (_buffer is not null && _buffer.Length - _written >= required)
        {
            return;
        }

        int capacity = _buffer is null ? 16 : _buffer.Length;
        while (capacity - _written < required)
        {
            capacity *= 2;
        }

        byte[] larger = ArrayPool<byte>.Shared.Rent(capacity);
        if (_buffer is not null)
        {
            _buffer.AsSpan(0, _written).CopyTo(larger);
            ArrayPool<byte>.Shared.Return(_buffer, clearArray: false);
        }

        _buffer = larger;
    }
}
