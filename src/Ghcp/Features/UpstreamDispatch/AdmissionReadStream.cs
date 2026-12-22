using Ghcp.Features.UpstreamAdmission;

namespace Ghcp.Features.UpstreamDispatch;

internal sealed class AdmissionReadStream(Stream inner, AdmissionLease lease) : Stream
{
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }

    public override int Read(byte[] buffer, int offset, int count) => End(inner.Read(buffer, offset, count), count);

    public override int Read(Span<byte> buffer) => End(inner.Read(buffer), buffer.Length);

    public override int ReadByte()
    {
        int value = inner.ReadByte();
        if (value < 0)
        {
            lease.Release();
        }

        return value;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        End(await inner.ReadAsync(buffer, cancellationToken), buffer.Length);

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void Flush() => inner.Flush();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // A partially read body keeps its slot until the exchange tears the upstream
            // response down; only reaching EOF (in End) frees it early.
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private int End(int read, int requested)
    {
        if (read == 0 && requested > 0)
        {
            lease.Release();
        }

        return read;
    }
}
