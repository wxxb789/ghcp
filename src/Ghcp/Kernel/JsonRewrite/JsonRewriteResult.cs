namespace Ghcp.Kernel.JsonRewrite;

public sealed class JsonRewriteResult
{
    public JsonRewriteResult(ReadOnlyMemory<byte> body, bool bodyChanged, IReadOnlyDictionary<string, string>? headers)
    {
        Body = body;
        BodyChanged = bodyChanged;
        Headers = headers;
    }

    public ReadOnlyMemory<byte> Body { get; }

    public bool BodyChanged { get; }

    public IReadOnlyDictionary<string, string>? Headers { get; }
}
