using System.Buffers;
using System.Text.Unicode;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The one stateful frame producer (strategy.ts:40-114): first truthy response id wins, item ids
/// are seeded only from `response.output_item.added` / `.done` frames with a numeric output_index
/// and a string item.id, and any frame carrying output_index + item_id is rewritten to the seed.
/// Frames are scanned once and rewritten in place only when an ID drifts; duplicate keys resolve
/// last-key-wins like JavaScript <c>JSON.parse</c>.
/// </summary>
public sealed class ResponsesStreamIdentityPatch
{
    private readonly Dictionary<double, string> _itemIdsByOutputIndex = [];
    private string? _responseId;

    public byte[] Patch(ReadOnlyMemory<byte> data, string? eventName)
    {
        if (!Utf8.IsValid(data.Span))
        {
            return data.ToArray();
        }

        ResponsesFrameFacts facts = ResponsesFrameScanner.Scan(data, out ResponsesFrameEdits edits);
        return Apply(facts, eventName, ref edits) ? ApplyEdits(data, edits) : data.ToArray();
    }

    internal bool Apply(in ResponsesFrameFacts facts, string? eventName, ref ResponsesFrameEdits edits)
    {
        if (!facts.IsValidObject)
        {
            return false;
        }

        int deletionCount = edits.Count;
        if (facts.ResponseId is { } responseId)
        {
            if (string.IsNullOrEmpty(_responseId))
            {
                if (!string.IsNullOrEmpty(responseId))
                {
                    _responseId = responseId;
                }
            }
            else if (!string.Equals(responseId, _responseId, StringComparison.Ordinal))
            {
                edits.Add(facts.ResponseIdStart, facts.ResponseIdEnd, _responseId);
            }
        }

        bool seedsItem = eventName is "response.output_item.added" or "response.output_item.done";
        if (seedsItem && facts.OutputIndex is { } seedIndex && facts.OutputItemId is { } itemId)
        {
            if (!_itemIdsByOutputIndex.TryGetValue(seedIndex, out string? stableId)
                || string.IsNullOrEmpty(stableId))
            {
                _itemIdsByOutputIndex[seedIndex] = itemId;
            }
            else if (!string.Equals(itemId, stableId, StringComparison.Ordinal))
            {
                edits.Add(facts.OutputItemIdStart, facts.OutputItemIdEnd, stableId);
            }
        }

        if (facts.OutputIndex is { } frameIndex
            && facts.ItemId is { } frameItemId
            && _itemIdsByOutputIndex.TryGetValue(frameIndex, out string? frameStableId)
            && !string.IsNullOrEmpty(frameStableId)
            && !string.Equals(frameItemId, frameStableId, StringComparison.Ordinal))
        {
            edits.Add(facts.ItemIdStart, facts.ItemIdEnd, frameStableId);
        }

        if (edits.Count == deletionCount)
        {
            return false;
        }

        edits.Normalize();
        return true;
    }

    internal static byte[] ApplyEdits(ReadOnlyMemory<byte> data, in ResponsesFrameEdits edits)
    {
        var buffer = new ArrayBufferWriter<byte>(data.Length + 32);
        int position = 0;
        for (int index = 0; index < edits.Count; index++)
        {
            ResponsesFrameEdits.Edit edit = edits[index];
            buffer.Write(data.Span[position..edit.Start]);
            if (edit.Value is not null)
            {
                buffer.Write(JsonWireString.Encode(edit.Value));
            }

            position = edit.End;
        }

        buffer.Write(data.Span[position..]);
        return buffer.WrittenSpan.ToArray();
    }
}
