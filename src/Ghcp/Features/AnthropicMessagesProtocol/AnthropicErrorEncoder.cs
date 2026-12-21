using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.AnthropicMessagesProtocol;

/// <summary>The Anthropic error dialect `{type:"error",error:{message,type,param?,code?,details?}}`.</summary>
public static class AnthropicErrorEncoder
{
    public const string ErrorContentType = "application/json;charset=utf-8";

    private const int UpstreamBodyMaxDepth = 1024;

    public static byte[] Encode(ProxyError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error.UpstreamBody is { } upstreamBody)
        {
            byte[]? encoded = EncodeUpstreamBody(upstreamBody);
            if (encoded is not null)
            {
                return encoded;
            }
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            ProxyErrorBody.WriteAnthropic(writer, error, ProxyErrorBody.TypeFor(error));
        }

        return buffer.WrittenSpan.ToArray();
    }

    public static async Task WriteAsync(HttpContext context, ProxyError error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(error);

        context.Response.StatusCode = error.HttpStatus;
        context.Response.ContentType = ErrorContentType;
        if (error.RetryAfter is { } retryAfter)
        {
            context.Response.Headers["retry-after"] = retryAfter;
        }

        byte[] body = Encode(error);
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    private static byte[]? EncodeUpstreamBody(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = UpstreamBodyMaxDepth });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty("type", out _))
            {
                return body;
            }

            var buffer = new ArrayBufferWriter<byte>(body.Length + 32);
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = UpstreamBodyMaxDepth }))
            {
                writer.WriteStartObject();
                writer.WriteString("type", "error");
                foreach (JsonProperty property in root.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    property.Value.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            return buffer.WrittenSpan.ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
