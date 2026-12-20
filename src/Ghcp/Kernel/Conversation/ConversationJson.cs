using System.Text.Json;

namespace Ghcp.Kernel.Conversation;

/// <summary>A contiguous JSON view; lease-backed views check the owning exchange's generation.</summary>
public readonly struct ConversationJson
{
    private readonly ReadOnlyMemory<byte> _memory;
    private readonly RequestBufferLease? _lease;
    private readonly int _generation;

    internal ConversationJson(ReadOnlyMemory<byte> memory, RequestBufferLease? lease, int generation)
    {
        _memory = memory;
        _lease = lease;
        _generation = generation;
    }

    /// <summary>Borrow a frame only until its synchronous callback finishes.</summary>
    public static ConversationJson BorrowFrame(ReadOnlyMemory<byte> data) => new(data, null, 0);

    /// <summary>Wrap already-owned bytes without copying. The caller must not mutate them.</summary>
    public static ConversationJson FromOwned(ReadOnlyMemory<byte> data) => new(data, null, 0);

    public ReadOnlyMemory<byte> Memory
    {
        get
        {
            _lease?.CheckGeneration(_generation);
            return _memory;
        }
    }

    public ReadOnlySpan<byte> Span => Memory.Span;

    public bool IsEmpty => Memory.IsEmpty;

    public ConversationJson Slice(int start, int length) => new(Memory.Slice(start, length), _lease, _generation);

    /// <summary>Capture the current value in a reader over this view; for containers, advance to its end token.</summary>
    public ConversationJson ReadValue(ref Utf8JsonReader reader)
    {
        ReadOnlyMemory<byte> memory = Memory;
        int start = checked((int)reader.TokenStartIndex);
        reader.Skip();
        int end = checked((int)reader.BytesConsumed);
        return new ConversationJson(memory[start..end], _lease, _generation);
    }

    /// <summary>Write a value already validated by the reader or synthesized as valid JSON.</summary>
    public void WriteTo(Utf8JsonWriter writer) => writer.WriteRawValue(Span, skipInputValidation: true);
}
