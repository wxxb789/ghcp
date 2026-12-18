using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.ChatCompletions;

public static class ChatCompletionsErrorEncoder
{
    public static string LocalErrorType(int status)
    {
        if (status == 404)
        {
            return "not_found_error";
        }

        if (status is >= 400 and < 500)
        {
            return "invalid_request_error";
        }

        return "error";
    }

    public static async Task WriteAsync(HttpContext context, ProxyError error)
    {
        context.Response.Clear();
        context.Response.StatusCode = error.HttpStatus;
        context.Response.ContentType = "application/json; charset=utf-8";

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            ProxyErrorBody.Write(writer, error, LocalErrorType(error.HttpStatus));
        }

        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }
}
