using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using static Ghcp.Features.CopilotChatWire.CopilotChatResponseFields;

namespace Ghcp.Features.CopilotChatWire;

/// <summary>Per-stream Chat delta assembly; emitted text slices borrow one contiguous SSE frame.</summary>
public sealed partial class CopilotChatSseDecoder(Action<string>? addEffect = null)
{
    private Dictionary<double, ChatToolLane>? _tools;
    private ChatToolLane? _unindexedTool;
    private ChatToolLane? _nullIndexedTool;
    private List<ChatToolLane>? _openTools;
    private ConversationTokenUsage? _usage;
    private ConversationStopReason _stopReason;
    private int _nextIndex;
    private int? _openTextIndex;
    private ConversationStreamPartKind _openTextKind;
    private bool _started;
    private bool _terminal;
    // Set only by a clean end ([DONE] or EOF), unlike _terminal which a malformed chunk also sets.
    private bool _cleanTerminal;

    /// <summary>True once the upstream declared a finish reason: a later cut loses no content.</summary>
    public bool HasStopReason => _stopReason != ConversationStopReason.None;

    /// <summary>
    /// True once the upstream ended cleanly ([DONE] or its own end of stream), so the final flush may
    /// ignore the upstream deadline. A malformed chunk is terminal too, but its error frame stays
    /// supervised by the deadline.
    /// </summary>
    internal bool CleanTerminal => _cleanTerminal;

    /// <summary>Consumes a single borrowed frame. False means no further frames are wanted.</summary>
    public bool DecodeFrame(ReadOnlyMemory<byte> data, Action<ConversationStreamEvent> emit)
    {
        JsonParseObserver.IrDecode();
        if (_terminal || data.IsEmpty)
        {
            return !_terminal;
        }

        if (data.Span.SequenceEqual("[DONE]"u8))
        {
            Complete(emit);
            return false;
        }

        data = EnsureValidUtf8(data);
        ChatResponseEnvelope header;
        ChatStreamDelta delta = default;
        ConversationStreamEvent.ResponseStartedEvent start = default;
        try
        {
            header = ReadEnvelope(ConversationJson.BorrowFrame(data));
            Require(header.ChoiceCount.HasValue);
            if (header.ChoiceCount != 0)
            {
                if (!_started)
                {
                    start = new(header.Id, header.Model, header.Usage);
                }

                delta = ReadDelta(header.Choice);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            Fail(ProxyError.Internal("Invalid upstream Chat Completions chunk."), emit);
            return false;
        }

        _usage = header.Usage ?? _usage;
        if (header.ChoiceCount == 0)
        {
            return true;
        }

        if (header.ChoiceCount > 1)
        {
            addEffect?.Invoke(MultipleChoicesEffect);
        }

        if (!_started)
        {
            _started = true;
            emit(start);
        }

        if (delta.Reasoning is { IsEmpty: false } thinking)
        {
            int index = OpenTextBlock(ConversationStreamPartKind.Reasoning, emit);
            emit(new ConversationStreamEvent.ReasoningDeltaEvent(index, thinking));
        }

        if (delta.Content is { IsEmpty: false } text)
        {
            int index = OpenTextBlock(ConversationStreamPartKind.Text, emit);
            emit(new ConversationStreamEvent.TextDeltaEvent(index, text));
        }

        if (delta.Tools is { Count: > 0 } tools)
        {
            // The reference closes the open text/thinking block before every tool delta batch,
            // even when the lane has not started yet or is already closed.
            CloseTextBlock(emit);
            foreach (ChatToolDelta tool in tools)
            {
                AppendTool(tool, emit);
            }
        }

        if (delta.StopReason != ConversationStopReason.None)
        {
            if (delta.StopReason == ConversationStopReason.ContentFilter)
            {
                addEffect?.Invoke(ContentFilterEffect);
            }

            _stopReason = delta.StopReason;
            CloseBlocks(emit);
        }

        return true;
    }

    /// <summary>Finalizes on either [DONE] or EOF, including the last reported usage.</summary>
    public void Complete(Action<ConversationStreamEvent> emit)
    {
        if (_terminal)
        {
            return;
        }

        _terminal = true;
        _cleanTerminal = true;
        if (!_started)
        {
            return;
        }

        CloseBlocks(emit);
        ConversationStopReason stop = _stopReason;
        if (stop == ConversationStopReason.None)
        {
            addEffect?.Invoke("lossy_missing_finish_defaulted");
            stop = ConversationStopReason.EndTurn;
        }

        emit(new ConversationStreamEvent.ResponseCompletedEvent(stop, _usage));
    }

    private void Fail(ProxyError error, Action<ConversationStreamEvent> emit)
    {
        _terminal = true;
        // Failure is terminal but deliberately does not complete open parts.
        emit(new ConversationStreamEvent.StreamFailedEvent(error));
    }

    private int OpenTextBlock(ConversationStreamPartKind kind, Action<ConversationStreamEvent> emit)
    {
        if (_openTextIndex is { } open && kind == _openTextKind)
        {
            return open;
        }

        CloseTextBlock(emit);
        int index = _nextIndex++;
        _openTextIndex = index;
        _openTextKind = kind;
        emit(new ConversationStreamEvent.PartStartedEvent(index, kind));
        return index;
    }

    private void CloseTextBlock(Action<ConversationStreamEvent> emit)
    {
        if (_openTextIndex is { } open)
        {
            _openTextIndex = null;
            emit(new ConversationStreamEvent.PartCompletedEvent(open));
        }
    }

    private void CloseBlocks(Action<ConversationStreamEvent> emit)
    {
        CloseTextBlock(emit);
        if (_openTools is not { } tools)
        {
            return;
        }

        // The reference sorts open lanes by their assigned output block index, not by Chat lane index.
        foreach (ChatToolLane lane in tools)
        {
            lane.Closed = true;
            emit(new ConversationStreamEvent.PartCompletedEvent(lane.OutputIndex!.Value));
        }

        tools.Clear();
    }

    private void AppendTool(ChatToolDelta tool, Action<ConversationStreamEvent> emit)
    {
        ChatToolLane lane = GetToolLane(tool);

        if (lane.Closed)
        {
            return;
        }

        if (lane.OutputIndex is not { } index)
        {
            ConversationText id = tool.Id.IsEmpty ? lane.Id : tool.Id;
            ConversationText name = tool.Name.IsEmpty ? lane.Name : tool.Name;
            if (id.IsEmpty || name.IsEmpty)
            {
                // Only values surviving across frame callbacks must be copied out of pooled SSE scratch.
                if (!tool.Id.IsEmpty)
                {
                    lane.Id = ConversationText.FromOwned(tool.Id.Decode());
                }

                if (!tool.Name.IsEmpty)
                {
                    lane.Name = ConversationText.FromOwned(tool.Name.Decode());
                }

                if (!tool.Arguments.IsEmpty)
                {
                    (lane.Arguments ??= new StringBuilder()).Append(tool.Arguments.Decode());
                }

                return;
            }

            index = _nextIndex++;
            lane.OutputIndex = index;
            (_openTools ??= []).Add(lane);
            emit(new ConversationStreamEvent.PartStartedEvent(index, ConversationStreamPartKind.ToolCall, id, name));
            lane.Id = default;
            lane.Name = default;
        }

        if (lane.Arguments is { } buffered)
        {
            lane.Arguments = null;
            emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(index, ConversationText.FromOwned(buffered.ToString())));
        }

        if (!tool.Arguments.IsEmpty)
        {
            emit(new ConversationStreamEvent.ToolArgumentsDeltaEvent(index, tool.Arguments));
        }
    }

    private ChatToolLane GetToolLane(ChatToolDelta tool)
    {
        return tool.Lane.Kind switch
        {
            ToolLaneKind.Indexed => GetIndexedToolLane(tool.Lane.Index),
            ToolLaneKind.Null => _nullIndexedTool ??= new ChatToolLane(),
            _ => _unindexedTool ??= new ChatToolLane(),
        };
    }

    private ChatToolLane GetIndexedToolLane(double index)
    {
        var tools = _tools ??= [];
        if (!tools.TryGetValue(index, out ChatToolLane? lane))
        {
            lane = new ChatToolLane();
            tools.Add(index, lane);
        }

        return lane;
    }

    private sealed class ChatToolLane
    {
        public int? OutputIndex;
        public bool Closed;
        public ConversationText Id;
        public ConversationText Name;
        public StringBuilder? Arguments;
    }
}
