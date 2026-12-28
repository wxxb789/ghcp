using System.Buffers;
using System.IO.Pipelines;
using Ghcp.Kernel.RequestBody;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Kernel.Conversation;

/// <summary>Single owner of the rented, contiguous request body for one exchange.</summary>
public sealed class RequestBufferLease : IDisposable
{
    private const int InitialBufferSize = 16 * 1024;
    private const int ActiveGeneration = 1;

    private byte[]? _buffer;
    private readonly int _length;
    private int _generation = ActiveGeneration;
    private readonly LeaseCheckedMemory _memoryManager;
    private readonly ReadOnlyMemory<byte> _view;

    private RequestBufferLease(byte[] buffer, int length)
    {
        _buffer = buffer;
        _length = length;
        _memoryManager = new LeaseCheckedMemory(this);
        _view = _memoryManager.Memory;
    }

    /// <summary>Borrowed until disposal. Use <see cref="Borrow"/> for retained, checked slices.</summary>
    public ReadOnlyMemory<byte> Memory
    {
        get
        {
            CheckGeneration(ActiveGeneration);
            return _view;
        }
    }

    /// <summary>Borrow the body with generation checks inherited by its slices.</summary>
    public ConversationJson Borrow() => new(Memory, this, ActiveGeneration);

    /// <summary>
    /// Array-backed body view for one HTTP transport send, valid only while the lease is alive.
    /// IR consumers must use <see cref="Memory"/> or <see cref="Borrow"/> for generation checks.
    /// </summary>
    internal ReadOnlyMemory<byte> TransportMemory(int offset = 0)
    {
        CheckGeneration(ActiveGeneration);
        if ((uint)offset > (uint)_length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        return _buffer!.AsMemory(offset, _length - offset);
    }

    /// <summary>Consume the body without taking ownership of the pipe reader.</summary>
    public static async ValueTask<RequestBufferLease> ReadAsync(
        PipeReader reader, CancellationToken cancellationToken = default)
        => await ReadAsync(reader, long.MaxValue, cancellationToken);

    /// <summary>
    /// Consume the body without taking ownership of the pipe reader, rejecting the first chunk that
    /// would grow the buffered body past <paramref name="maxBytes"/> with the shared 413 response.
    /// </summary>
    public static async ValueTask<RequestBufferLease> ReadAsync(
        PipeReader reader, long maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        byte[]? buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
        int length = 0;
        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);
                ReadOnlySequence<byte> sequence = result.Buffer;
                SequencePosition consumed = sequence.Start;
                try
                {
                    if (result.IsCanceled)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }

                    long requiredLong = (long)length + sequence.Length;
                    if (requiredLong > maxBytes)
                    {
                        throw new BadHttpRequestException(
                            RequestLimits.TooLargeMessage, StatusCodes.Status413PayloadTooLarge);
                    }

                    int required = checked((int)requiredLong);
                    if (required > buffer.Length)
                    {
                        int capacity = Math.Max(required, (int)Math.Min((long)buffer.Length * 2, Array.MaxLength));
                        byte[] larger = ArrayPool<byte>.Shared.Rent(capacity);
                        buffer.AsSpan(0, length).CopyTo(larger);
                        ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                        buffer = larger;
                    }

                    sequence.CopyTo(buffer.AsSpan(length));
                    length = required;
                    consumed = sequence.End;
                }
                finally
                {
                    reader.AdvanceTo(consumed);
                }

                if (result.IsCompleted)
                {
                    var lease = new RequestBufferLease(buffer, length);
                    buffer = null;
                    return lease;
                }
            }
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _generation, ActiveGeneration + 1) == ActiveGeneration)
        {
            ArrayPool<byte>.Shared.Return(_buffer!, clearArray: true);
            _buffer = null;
        }
    }

    internal void CheckGeneration(int generation) =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _generation) != generation, this);

    private sealed class LeaseCheckedMemory(RequestBufferLease owner) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan()
        {
            owner.CheckGeneration(ActiveGeneration);
            return owner._buffer.AsSpan(0, owner._length);
        }

        public override MemoryHandle Pin(int elementIndex = 0) =>
            throw new NotSupportedException("Pinning a pooled request buffer view is not supported.");

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
