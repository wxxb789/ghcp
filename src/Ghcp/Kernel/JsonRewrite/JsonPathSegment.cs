namespace Ghcp.Kernel.JsonRewrite;

public readonly record struct JsonPathSegment(
    string? Property,
    int Index,
    bool IsArray,
    bool IsWildcard)
{
    public static JsonPathSegment ForProperty(string property) => new(property, -1, false, false);

    public static JsonPathSegment ForIndex(int index) => new(null, index, true, false);

    public static JsonPathSegment ForWildcard() => new(null, -1, true, true);

    public string Format() => IsArray ? (IsWildcard ? "[*]" : $"[{Index}]") : Property!;
}
