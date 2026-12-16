using System.Buffers;
using System.Globalization;
using System.Text;

namespace Ghcp.Kernel.Sse;

/// <summary>
/// Incremental server-sent events parser. Every complete line is consumed from the supplied
/// <see cref="SequenceReader{T}"/>; a frame stays pending until its dispatching blank line arrives, so
/// the caller may append more bytes and resume without losing partial fields.
/// </summary>
public sealed class SseFrameReader
{
    private const byte LineFeed = 0x0A;

    private readonly StringBuilder _data = new();
    private string? _event;
    private string? _id;
    private int? _retry;
    private bool _hasField;
    private bool _hasData;

    /// <summary>
    /// Returns the next dispatched frame, advancing <paramref name="reader"/> past the lines it consumed.
    /// Returns <see langword="false"/> without consuming an incomplete line when more bytes are needed.
    /// </summary>
    public bool TryRead(ref SequenceReader<byte> reader, out SseFrame frame)
    {
        while (TryReadLine(ref reader, out ReadOnlySequence<byte> line))
        {
            if (line.IsEmpty)
            {
                if (!_hasField)
                {
                    continue;
                }

                frame = Take();
                return true;
            }

            if (line.Slice(0, 1).FirstSpan[0] == (byte)':')
            {
                continue;
            }

            Apply(line);
        }

        frame = null!;
        return false;
    }

    private static bool TryReadLine(ref SequenceReader<byte> reader, out ReadOnlySequence<byte> line)
    {
        SequenceReader<byte> local = reader;

        if (!local.TryReadTo(out ReadOnlySequence<byte> slice, LineFeed, advancePastDelimiter: true))
        {
            line = default;
            return false;
        }

        if (slice.Length > 0 && slice.Slice(slice.Length - 1).FirstSpan[0] == (byte)'\r')
        {
            slice = slice.Slice(0, slice.Length - 1);
        }

        reader = local;
        line = slice;
        return true;
    }

    private void Apply(ReadOnlySequence<byte> line)
    {
        string text = Encoding.UTF8.GetString(line);
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        string field = colon < 0 ? text : text[..colon];
        string value = colon < 0 ? string.Empty : text[(colon + 1)..];

        if (value.StartsWith(' '))
        {
            value = value[1..];
        }

        switch (field)
        {
            case "data":
                if (_hasData)
                {
                    _data.Append('\n');
                }

                _data.Append(value);
                _hasData = true;
                _hasField = true;
                break;
            case "event":
                _event = value;
                _hasField = true;
                break;
            case "id":
                if (value.AsSpan().IndexOf('\0') < 0)
                {
                    _id = value;
                    _hasField = true;
                }

                break;
            case "retry":
                if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int retry))
                {
                    _retry = retry;
                    _hasField = true;
                }

                break;
            default:
                break;
        }
    }

    private SseFrame Take()
    {
        SseFrame frame = new() { Event = _event, Id = _id, Retry = _retry, Data = _data.ToString() };
        _data.Clear();
        _event = null;
        _id = null;
        _retry = null;
        _hasField = false;
        _hasData = false;
        return frame;
    }
}
