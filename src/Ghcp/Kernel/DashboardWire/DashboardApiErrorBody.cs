using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ghcp.Kernel.DashboardWire;

/// <summary>The fixed 403 body every Dashboard access rejection returns.</summary>
public static class DashboardApiErrorBody
{
    public const string ForbiddenMessage = "Dashboard access is restricted to the local machine.";
    public const string ErrorType = "invalid_request_error";

    public static byte[] Forbidden { get; } = Encoding.UTF8.GetBytes(
        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}""");

    public static byte[] Error(string message)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("message", message);
            writer.WriteString("type", ErrorType);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
