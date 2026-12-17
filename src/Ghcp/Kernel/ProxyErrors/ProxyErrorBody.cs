using System.Buffers;
using System.Text.Json;

namespace Ghcp.Kernel.ProxyErrors;

/// <summary>ghc-proxy's `{error:{message,type}}` body, shared by every encoder that carries this shape.</summary>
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

    public static byte[] Encode(string message, string type)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, message, type);
        }

        return buffer.WrittenSpan.ToArray();
    }
}
