using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesStreamEncoder
{
    private readonly ResponsesResponseDecoration? _decoration;
    private readonly Action<byte[]>? _onTerminalResponse;

    private void WriteEnvelopeEvent(
        string eventName,
        string status,
        Action<Utf8JsonWriter> writeOutput,
        string outputText,
        ConversationTokenUsage? usage,
        string? errorMessage,
        string? incompleteReason)
    {
        if (_decoration is null && _onTerminalResponse is null)
        {
            EmitEvent(eventName, writer =>
            {
                writer.WritePropertyName("response");
                writer.WriteStartObject();
                OpenAiResponsesResponseEncoder.WriteHeader(
                    writer,
                    _context,
                    _responseId,
                    _model,
                    _createdAt,
                    status);
                writer.WriteStartArray("output");
                writeOutput(writer);
                writer.WriteEndArray();
                writer.WriteString("output_text", outputText);
                writer.WriteString("status", status);
                OpenAiResponsesResponseEncoder.WriteUsage(writer, usage);
                WriteError(writer, errorMessage);
                OpenAiResponsesResponseEncoder.WriteIncompleteDetails(writer, incompleteReason);
                writer.WriteEndObject();
            });
            return;
        }

        var responseBuffer = new ArrayBufferWriter<byte>(1024);
        using (var responseWriter = new Utf8JsonWriter(responseBuffer))
        {
            responseWriter.WriteStartObject();
            OpenAiResponsesResponseEncoder.WriteHeader(
                responseWriter,
                _context,
                _responseId,
                _model,
                _createdAt,
                status,
                _decoration);
            responseWriter.WriteStartArray("output");
            writeOutput(responseWriter);
            responseWriter.WriteEndArray();
            responseWriter.WriteString("output_text", outputText);
            responseWriter.WriteString("status", status);
            OpenAiResponsesResponseEncoder.WriteUsage(responseWriter, usage);
            WriteError(responseWriter, errorMessage);
            OpenAiResponsesResponseEncoder.WriteIncompleteDetails(responseWriter, incompleteReason);
            responseWriter.WriteEndObject();
        }

        byte[] responseBytes = responseBuffer.WrittenSpan.ToArray();
        EmitEvent(eventName, writer =>
        {
            writer.WritePropertyName("response");
            writer.WriteRawValue(responseBytes, skipInputValidation: true);
        });
        if (eventName is "response.completed" or "response.incomplete" or "response.failed")
        {
            _onTerminalResponse?.Invoke(responseBytes);
        }
    }

    private static void WriteError(Utf8JsonWriter writer, string? errorMessage)
    {
        if (errorMessage is null)
        {
            writer.WriteNull("error");
            return;
        }

        writer.WriteStartObject("error");
        writer.WriteString("message", errorMessage);
        writer.WriteString("type", "server_error");
        writer.WriteEndObject();
    }
}
