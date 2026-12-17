namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// One parse pass over the contiguous request buffer. The protocol validator runs in the same pass
/// and fills the protocol facts and <see cref="RequestFacts"/>; a rejected request is never rewritten.
/// </summary>
public static class RequestFactsScanner
{
    public static JsonRewriteParseResult Scan(ReadOnlyMemory<byte> body) =>
        JsonRewriteParser.Parse(body, rejectDuplicateKeys: true);
}
