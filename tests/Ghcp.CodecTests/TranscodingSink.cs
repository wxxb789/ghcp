using System.Buffers;
using System.IO.Pipelines;

namespace Ghcp.CodecTests;

/// <summary>
/// A response writer that keeps its one buffer across iterations, as Kestrel's pooled pipe does, so the
/// output itself is not charged to the stage under measurement.
/// </summary>
internal sealed class TranscodingSink : PipeWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new(4 * 1024 * 1024);

    public int Written => _buffer.WrittenCount;

    public void Reset() => _buffer.ResetWrittenCount();

    public override void Advance(int bytes) => _buffer.Advance(bytes);

    public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);

    public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);

    public override void CancelPendingFlush()
    {
    }

    public override void Complete(Exception? exception = null)
    {
    }

    public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) => default;
}
