using System.Buffers;
using System.Text;

namespace Ghcp.Kernel.Sse;

/// <summary>
/// Incremental server-sent events parser. Every complete line is consumed from the supplied
/// <see cref="SequenceReader{T}"/>; a frame stays pending until its dispatching blank line arrives, so
/// the caller may append more bytes and resume without losing partial fields. At end of stream the
/// caller passes <c>isFinalBlock: true</c> so a trailing CR completes its line instead of waiting for
/// a following byte that never arrives.
/// Dispatched payloads borrow this reader's scratch buffer until the next <see cref="TryRead"/>
/// or <see cref="Dispose"/> call.
/// </summary>
public sealed class SseFrameReader : IDisposable
{
    private const int InitialBufferSize = 256;
    private const byte LineFeed = (byte)'\n';
    private const byte CarriageReturn = (byte)'\r';

    private byte[]? _buffer;
    private int _dataLength;
    private string? _event;
    private string? _id;
    private int? _retry;
    private bool _hasData;
    private bool _atStart = true;
    private bool _disposed;

    /// <summary>
    /// Returns the next dispatched frame, advancing <paramref name="reader"/> past the lines it consumed.
    /// Returns <see langword="false"/> without consuming an incomplete line, including when a trailing CR
    /// needs another byte to distinguish CR from CRLF. On success <paramref name="frame"/> is borrowed
    /// until the next <see cref="TryRead"/> or <see cref="Dispose"/> call.
    /// </summary>
    /// <param name="isFinalBlock">
    /// <see langword="true"/> once the caller will append no more bytes: a stream that ends
    /// <c>data: tail\r\r</c> then dispatches, because the trailing CR is a line end at EOF. An event
    /// still missing its blank line is discarded, as the SSE spec requires.
    /// </param>
    public bool TryRead(scoped ref SequenceReader<byte> reader, out SseFrame frame, bool isFinalBlock = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        while (TryReadLine(ref reader, isFinalBlock, out ReadOnlySequence<byte> line))
        {
            if (_atStart)
            {
                _atStart = false;
                SequenceReader<byte> prefix = new(line);
                if (prefix.IsNext("\uFEFF"u8, advancePast: true))
                {
                    line = prefix.UnreadSequence;
                }
            }

            if (!line.IsEmpty)
            {
                Apply(line);
                continue;
            }

            if (_hasData)
            {
                frame = new SseFrame(_event, _id, _retry, _buffer.AsMemory(0, _dataLength));
                ResetFrame();
                return true;
            }

            ResetFrame();
        }

        frame = default;
        return false;
    }

    /// <summary>Returns the pooled buffer and invalidates any borrowed frame payload.</summary>
    public void Dispose()
    {
        _disposed = true;
        if (_buffer is { } buffer)
        {
            _buffer = null;
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }

        ResetFrame();
    }

    private static bool TryReadLine(ref SequenceReader<byte> reader, bool isFinalBlock, out ReadOnlySequence<byte> line)
    {
        SequenceReader<byte> local = reader;

        if (!local.TryReadToAny(out line, "\r\n"u8, advancePastDelimiter: false))
        {
            return false;
        }

        local.TryRead(out byte terminator);
        if (terminator == CarriageReturn)
        {
            if (local.End && !isFinalBlock)
            {
                line = default;
                return false;
            }

            local.IsNext(LineFeed, advancePast: true);
        }

        reader = local;
        return true;
    }

    private void Apply(ReadOnlySequence<byte> line)
    {
        SequenceReader<byte> fields = new(line);
        ReadOnlySequence<byte> value = default;
        if (fields.TryReadTo(out ReadOnlySequence<byte> name, (byte)':'))
        {
            if (name.IsEmpty)
            {
                return;
            }

            fields.IsNext((byte)' ', advancePast: true);
            value = fields.UnreadSequence;
        }
        else
        {
            name = line;
        }

        SequenceReader<byte> field = new(name);
        switch (name.Length)
        {
            case 4 when field.IsNext("data"u8):
                AppendData(value);
                break;
            case 5 when field.IsNext("event"u8):
                _event = Encoding.UTF8.GetString(value);
                break;
            case 2 when field.IsNext("id"u8) && value.PositionOf((byte)0) is null:
                _id = Encoding.UTF8.GetString(value);
                break;
            case 5 when field.IsNext("retry"u8) && TryParseRetry(value, out int retry):
                _retry = retry;
                break;
        }
    }

    private void AppendData(ReadOnlySequence<byte> value)
    {
        int required = checked(_dataLength + (_hasData ? 1 : 0) + (int)value.Length);
        byte[] buffer = _buffer is { } current && required <= current.Length ? current : GrowBuffer(required);

        if (_hasData)
        {
            buffer[_dataLength++] = LineFeed;
        }

        value.CopyTo(buffer.AsSpan(_dataLength, required - _dataLength));
        _dataLength = required;
        _hasData = true;
    }

    private byte[] GrowBuffer(int required)
    {
        byte[]? previous = _buffer;
        int capacity = previous is null ? InitialBufferSize : (int)Math.Min(previous.Length * 2L, Array.MaxLength);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(required, capacity));

        if (previous is not null)
        {
            previous.AsSpan(0, _dataLength).CopyTo(buffer);
            ArrayPool<byte>.Shared.Return(previous, clearArray: true);
        }

        _buffer = buffer;
        return buffer;
    }

    private static bool TryParseRetry(ReadOnlySequence<byte> value, out int retry)
    {
        retry = 0;
        if (value.IsEmpty)
        {
            return false;
        }

        // Parse invariant decimal digits directly so a segmented value needs no temporary buffer.
        foreach (ReadOnlyMemory<byte> segment in value)
        {
            foreach (byte character in segment.Span)
            {
                int digit = character - (byte)'0';
                if ((uint)digit > 9 || retry > (int.MaxValue - digit) / 10)
                {
                    return false;
                }

                retry = retry * 10 + digit;
            }
        }

        return true;
    }

    private void ResetFrame()
    {
        _dataLength = 0;
        _event = null;
        _id = null;
        _retry = null;
        _hasData = false;
    }
}
