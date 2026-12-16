using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.ModelsList;

/// <summary>
/// ghc-proxy models/handler.ts: every entry carries the OpenAI and Anthropic fields in this key order;
/// a missing vendor/name is omitted (JSON.stringify drops undefined), an explicit null stays.
/// </summary>
public static class ModelsListProjection
{
    public const string CreatedAt = "1970-01-01T00:00:00.000Z";

    public static byte[] Build(IReadOnlyList<CopilotModel> models)
    {
        var buffer = new ArrayBufferWriter<byte>(models.Count * 192 + 64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("object", "list");
            writer.WriteStartArray("data");

            foreach (CopilotModel model in models)
            {
                writer.WriteStartObject();
                writer.WriteString("id", model.Id.GetString());
                writer.WriteString("object", "model");
                writer.WriteString("type", "model");
                writer.WriteNumber("created", 0);
                writer.WriteString("created_at", CreatedAt);

                if (model.Vendor.ValueKind != JsonValueKind.Undefined)
                {
                    writer.WritePropertyName("owned_by");
                    model.Vendor.WriteTo(writer);
                }

                if (model.Name.ValueKind != JsonValueKind.Undefined)
                {
                    writer.WritePropertyName("display_name");
                    model.Name.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("has_more", false);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    public static async Task WriteAsync(HttpContext context, IReadOnlyList<CopilotModel> models, CancellationToken cancellationToken)
    {
        byte[] body = Build(models);
        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(body, cancellationToken);
    }

    public static Task WriteErrorAsync(HttpContext context, int status, string message, string type, string? retryAfter)
    {
        return WriteBodyAsync(context, status, EncodeError(message, type), retryAfter);
    }

    public static Task WriteBodyAsync(HttpContext context, int status, byte[] body, string? retryAfter)
    {
        if (retryAfter is not null)
        {
            context.Response.Headers["retry-after"] = retryAfter;
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        return context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();
    }

    public static byte[] EncodeError(string message, string type)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("message", message);
            writer.WriteString("type", type);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
