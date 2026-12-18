namespace Ghcp.Kernel.JsonRewrite;

public enum JsonRewriteParseFailure
{
    None,
    InvalidUtf8,
    Malformed,
    DuplicateKey,
}
