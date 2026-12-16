namespace Ghcp.Kernel.Sse;

/// <summary>
/// One dispatched server-sent event. Its payload is borrowed from the reader and is valid only
/// until the next <see cref="SseFrameReader.TryRead"/> or <see cref="SseFrameReader.Dispose"/> call.
/// </summary>
public readonly ref struct SseFrame
{
    internal SseFrame(string? eventName, string? id, int? retry, ReadOnlyMemory<byte> data)
    {
        Event = eventName;
        Id = id;
        Retry = retry;
        Data = data;
    }

    /// <summary>The <c>event</c> field, or <see langword="null"/> when the frame declares none.</summary>
    public string? Event { get; }

    /// <summary>The last valid <c>id</c> field in the frame, or <see langword="null"/>.</summary>
    public string? Id { get; }

    /// <summary>The last valid <c>retry</c> field in milliseconds in the frame, or <see langword="null"/>.</summary>
    public int? Retry { get; }

    /// <summary>
    /// The contiguous UTF-8 bytes of the <c>data</c> lines joined with LF. This memory is borrowed;
    /// copy it if needed beyond the next <see cref="SseFrameReader.TryRead"/> or
    /// <see cref="SseFrameReader.Dispose"/> call.
    /// </summary>
    public ReadOnlyMemory<byte> Data { get; }
}
