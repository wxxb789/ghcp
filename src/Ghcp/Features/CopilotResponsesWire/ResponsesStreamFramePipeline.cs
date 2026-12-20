using System.IO.Pipelines;
using System.Text;
using System.Text.Unicode;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The production Responses SSE frame pass: invalid UTF-8 data bytes are replaced with U+FFFD
/// before scanning and writing (matching fetch-event-stream's TextDecoder), one scan feeds both
/// identity edits and terminal observation, and mutated frames are written by span range.
/// </summary>
public sealed class ResponsesStreamFramePipeline
{
    private readonly ResponsesStreamIdentityPatch _identity = new();
    private readonly ResponsesTerminalObserver _observer = new();

    public void WriteFrame(
        PipeWriter writer,
        in SseFrame frame,
        Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? rewriteData = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ReadOnlyMemory<byte> data = SanitizeData(frame.Data);
        data = rewriteData?.Invoke(data) ?? data;
        ResponsesFrameFacts facts = ResponsesFrameScanner.Scan(data, out ResponsesFrameEdits edits);
        bool hasIdentityDrift = _identity.Apply(facts, frame.Event, ref edits);
        _observer.Observe(facts);
        if (hasIdentityDrift)
        {
            CopilotResponsesFrameWriter.WriteFrame(writer, frame.Event, frame.Id, data, edits);
        }
        else
        {
            CopilotResponsesFrameWriter.WriteFrame(writer, frame.Event, frame.Id, data);
        }
    }

    public PatchTerminal Complete(bool clientAborted, bool upstreamFailed = false) =>
        _observer.Complete(clientAborted, upstreamFailed);

    private static ReadOnlyMemory<byte> SanitizeData(ReadOnlyMemory<byte> data)
    {
        if (Utf8.IsValid(data.Span))
        {
            return data;
        }

        return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data.Span));
    }
}
