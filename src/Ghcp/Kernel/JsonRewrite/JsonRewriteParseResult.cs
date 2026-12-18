namespace Ghcp.Kernel.JsonRewrite;

public sealed class JsonRewriteParseResult
{
    private JsonRewriteParseResult(
        JsonRewriteNode? root,
        ReadOnlyMemory<byte> source,
        bool hadBom,
        JsonRewriteParseFailure failure,
        string? error)
    {
        Root = root;
        Source = source;
        HadBom = hadBom;
        Failure = failure;
        Error = error;
    }

    public JsonRewriteNode? Root { get; }

    public ReadOnlyMemory<byte> Source { get; }

    public bool HadBom { get; }

    public JsonRewriteParseFailure Failure { get; }

    public string? Error { get; }

    public bool Success => Failure == JsonRewriteParseFailure.None && Root is not null;

    internal static JsonRewriteParseResult Ok(JsonRewriteNode root, ReadOnlyMemory<byte> source, bool hadBom) =>
        new(root, source, hadBom, JsonRewriteParseFailure.None, null);

    internal static JsonRewriteParseResult Fail(JsonRewriteParseFailure failure, string? error) =>
        new(null, default, false, failure, error);
}
