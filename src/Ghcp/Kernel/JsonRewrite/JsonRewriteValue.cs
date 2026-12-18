using System.Text;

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

    public static JsonRewriteValue Text(string value) => new(JsonWireString.Encode(value));

    public static JsonRewriteValue Boolean(bool value) => new(Encoding.UTF8.GetBytes(value ? "true" : "false"));

    public static JsonRewriteValue Null { get; } = new(Encoding.UTF8.GetBytes("null"));
}
