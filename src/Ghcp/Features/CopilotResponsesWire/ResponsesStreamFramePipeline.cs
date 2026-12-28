using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Ghcp.Features.OpenAiResponsesProtocol;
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
    private static readonly JsonDocumentOptions DecoratedParseOptions = new()
    {
        MaxDepth = 1024,
    };

    private readonly ResponsesStreamIdentityPatch _identity = new();
    private readonly ResponsesTerminalObserver _observer = new();
    private readonly ResponsesResponseDecoration? _decoration;
    private readonly Action<JsonObject>? _onTerminalResponse;

    public ResponsesStreamFramePipeline(
        ResponsesResponseDecoration? decoration = null,
        Action<JsonObject>? onTerminalResponse = null)
    {
        _decoration = decoration;
        _onTerminalResponse = onTerminalResponse;
    }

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
        if ((_decoration is not null || _onTerminalResponse is not null) && facts.IsValidObject)
        {
            WriteDecoratedFrame(writer, in frame, data, in edits, hasIdentityDrift, facts);
            return;
        }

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

    private void WriteDecoratedFrame(
        PipeWriter writer,
        in SseFrame frame,
        ReadOnlyMemory<byte> data,
        in ResponsesFrameEdits edits,
        bool hasIdentityDrift,
        in ResponsesFrameFacts facts)
    {
        ReadOnlyMemory<byte> edited = hasIdentityDrift
            ? ResponsesStreamIdentityPatch.ApplyEdits(data, edits)
            : data;
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(edited.Span, documentOptions: DecoratedParseOptions);
        }
        catch (JsonException)
        {
            CopilotResponsesFrameWriter.WriteFrame(writer, frame.Event, frame.Id, edited);
            return;
        }

        JsonObject? terminalResponse = null;
        bool decorated = false;
        if (parsed is JsonObject root && root["response"] is JsonObject response)
        {
            JsonObject finalResponse = _decoration is not null
                ? _decoration.Decorate(response)
                : (JsonObject)response.DeepClone();
            if (_decoration is not null)
            {
                root["response"] = finalResponse;
                decorated = true;
            }

            if (facts.Type is "response.completed" or "response.incomplete" or "response.failed")
            {
                terminalResponse = (JsonObject)finalResponse.DeepClone();
            }
        }

        byte[] output = decorated && parsed is JsonObject decoratedRoot
            ? Encoding.UTF8.GetBytes(decoratedRoot.ToJsonString())
            : edited.ToArray();
        CopilotResponsesFrameWriter.WriteFrame(writer, frame.Event, frame.Id, output);
        if (terminalResponse is not null)
        {
            _onTerminalResponse?.Invoke(terminalResponse);
        }
    }

    private static ReadOnlyMemory<byte> SanitizeData(ReadOnlyMemory<byte> data)
    {
        if (Utf8.IsValid(data.Span))
        {
            return data;
        }

        return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(data.Span));
    }
}
