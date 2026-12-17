using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>Constant value for <see cref="JsonRewriteOpKind.SetAtPath"/>; kept as encoded JSON bytes.</summary>
public sealed class JsonRewriteValue
{
    private JsonRewriteValue(byte[] encoded)
    {
        Encoded = encoded;
    }

    public byte[] Encoded { get; }

    public static JsonRewriteValue FromRawJson(byte[] encoded) => new(encoded);

    public static JsonRewriteValue FromRawJson(string encoded) => new(Encoding.UTF8.GetBytes(encoded));

    public static JsonRewriteValue Text(string value)
    {
        var buffer = new ArrayBufferWriter<byte>(value.Length + 2);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(value);
        }

        return new JsonRewriteValue(buffer.WrittenSpan.ToArray());
    }

    public static JsonRewriteValue Boolean(bool value) => new(Encoding.UTF8.GetBytes(value ? "true" : "false"));

    public static JsonRewriteValue Null { get; } = new(Encoding.UTF8.GetBytes("null"));
}
