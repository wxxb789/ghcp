using System.Buffers;
using System.Text.Json;

namespace Ghcp.Kernel.ProxyErrors;

/// <summary>ghc-proxy's `{error:{message,type,param?,code?,details?}}` body.</summary>
public static class ProxyErrorBody
{
    public static void Write(Utf8JsonWriter writer, string message, string type)
    {
        writer.WriteStartObject();
        writer.WriteStartObject("error");
        writer.WriteString("message", message);
        writer.WriteString("type", type);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    public static void Write(Utf8JsonWriter writer, ProxyError error, string type)
    {
        writer.WriteStartObject();
        WritePayload(writer, error, type);
        writer.WriteEndObject();
    }

    public static void WriteAnthropic(Utf8JsonWriter writer, ProxyError error, string type)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "error");
        WritePayload(writer, error, type);
        writer.WriteEndObject();
    }

    private static void WritePayload(Utf8JsonWriter writer, ProxyError error, string type)
    {
        writer.WriteStartObject("error");
        writer.WriteString("message", error.Message);
        writer.WriteString("type", type);
        if (error.Param is not null)
        {
            writer.WriteString("param", error.Param);
        }

        if (error.Code is not null)
        {
            writer.WriteString("code", error.Code);
        }

        if (error.Details is { Count: > 0 } details)
        {
            writer.WriteStartArray("details");
            foreach (ProxyErrorDetail detail in details)
            {
                writer.WriteStartObject();
                writer.WriteStartArray("path");
                foreach (object segment in detail.Path)
                {
                    switch (segment)
                    {
                        case string name:
                            writer.WriteStringValue(name);
                            break;
                        case int index:
                            writer.WriteNumberValue(index);
                            break;
                        default:
                            writer.WriteStringValue(segment.ToString());
                            break;
                    }
                }

                writer.WriteEndArray();
                writer.WriteString("message", detail.Message);
                if (detail.Code is not null)
                {
                    writer.WriteString("code", detail.Code);
                }

                if (detail.Expected is not null)
                {
                    writer.WriteString("expected", detail.Expected);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    public static byte[] Encode(string message, string type)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, message, type);
        }

        return buffer.WrittenSpan.ToArray();
    }

    public static byte[] Encode(ProxyError error, string type)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, error, type);
        }

        return buffer.WrittenSpan.ToArray();
    }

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

    public static string TypeFor(ProxyError error) =>
        error.Kind switch
        {
            ProxyErrorKind.NotFound => "not_found_error",
            ProxyErrorKind.QueueFull => "overloaded_error",
            ProxyErrorKind.LocalCapacity => error.HttpStatus switch
            {
                429 => "rate_limit_error",
                529 => "overloaded_error",
                _ => "timeout_error",
            },
            ProxyErrorKind.RateLimited => "rate_limit_error",
            ProxyErrorKind.ApprovalRejected => "forbidden",
            ProxyErrorKind.Timeout => "timeout_error",
            // The bridge's non-stream upstream failure is a 502 translation_error with a code; every
            // other 5xx translation failure keeps the historical error type.
            ProxyErrorKind.TranslationFailure => error.HttpStatus >= 500
                ? (error.Code is not null ? "translation_error" : "error")
                : "translation_error",
            ProxyErrorKind.LocalRefusal or ProxyErrorKind.MisdirectedHost => "invalid_request_error",
            ProxyErrorKind.UpstreamError => error.HttpStatus switch
            {
                429 => "rate_limit_error",
                529 => "overloaded_error",
                _ => "upstream_error",
            },
            ProxyErrorKind.InvalidRequest => LocalErrorType(error.HttpStatus),
            _ => "error",
        };
}
