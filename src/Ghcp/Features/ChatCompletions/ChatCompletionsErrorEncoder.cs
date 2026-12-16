using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.ChatCompletions;

public static class ChatCompletionsErrorEncoder
{
    public static async Task WriteAsync(HttpContext context, ProxyError error)
    {
        context.Response.Clear();
        context.Response.StatusCode = error.HttpStatus;
        context.Response.ContentType = "application/json; charset=utf-8";

        var buffer = new ArrayBufferWriter<byte>(256);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("message", error.Message);
            writer.WriteString("type", "error");
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }
}
