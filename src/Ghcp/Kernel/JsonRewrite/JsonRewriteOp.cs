namespace Ghcp.Kernel.JsonRewrite;

/// <summary>One operation of the closed patch vocabulary (canonical-ir.md section 5).</summary>
public sealed class JsonRewriteOp
{
    private JsonRewriteOp(JsonRewriteOpKind kind, JsonPath path)
    {
        Kind = kind;
        Path = path;
    }

    public JsonRewriteOpKind Kind { get; }

    public JsonPath Path { get; }

    public JsonRewriteValue? Value { get; private init; }

    public JsonPatchPredicate Predicate { get; private init; }

    public string? NewName { get; private init; }

    public string[]? AllowedKeys { get; private init; }

    public JsonPatchPredicate When { get; private init; }

    public JsonSubtreeProducer Producer { get; private init; }

    public JsonStringTransform Transform { get; private init; }

    public double? Minimum { get; private init; }

    public double? Maximum { get; private init; }

    public string? HeaderName { get; private init; }

    public string? HeaderValue { get; private init; }

    public static JsonRewriteOp SetAtPath(string path, JsonRewriteValue value) =>
        new(JsonRewriteOpKind.SetAtPath, JsonPath.Parse(path)) { Value = value };

    public static JsonRewriteOp RemoveAtPath(string path, JsonPatchPredicate when = JsonPatchPredicate.None) =>
        new(JsonRewriteOpKind.RemoveAtPath, JsonPath.Parse(path)) { Predicate = when };

    public static JsonRewriteOp RemoveRootProperty(string name) =>
        new(JsonRewriteOpKind.RemoveAtPath, JsonPath.FromRootProperty(name));

    public static JsonRewriteOp RenameKey(string path, string newName) =>
        new(JsonRewriteOpKind.RenameKey, JsonPath.Parse(path)) { NewName = newName };

    public static JsonRewriteOp ProjectObject(
        string path,
        string[] allowedKeys,
        JsonPatchPredicate when = JsonPatchPredicate.None) =>
        new(JsonRewriteOpKind.ProjectObject, JsonPath.Parse(path)) { AllowedKeys = allowedKeys, When = when };

    public static JsonRewriteOp RemoveArrayElementsWhere(string path, JsonPatchPredicate predicate) =>
        new(JsonRewriteOpKind.RemoveArrayElementsWhere, JsonPath.Parse(path)) { Predicate = predicate };

    public static JsonRewriteOp ReplaceSubtree(
        string path,
        JsonSubtreeProducer producer,
        JsonPatchPredicate when = JsonPatchPredicate.None) =>
        new(JsonRewriteOpKind.ReplaceSubtree, JsonPath.Parse(path)) { Producer = producer, When = when };

    public static JsonRewriteOp RewriteString(
        string path,
        JsonStringTransform transform,
        JsonPatchPredicate when = JsonPatchPredicate.None) =>
        new(JsonRewriteOpKind.RewriteString, JsonPath.Parse(path)) { Transform = transform, When = when };

    public static JsonRewriteOp ClampNumber(string path, double? minimum = null, double? maximum = null) =>
        new(JsonRewriteOpKind.ClampNumber, JsonPath.Parse(path)) { Minimum = minimum, Maximum = maximum };

    public static JsonRewriteOp HeaderSet(string name, string value) =>
        new(JsonRewriteOpKind.HeaderSet, JsonPath.Root) { HeaderName = name, HeaderValue = value };

    public static JsonRewriteOp HeaderRemove(string name) =>
        new(JsonRewriteOpKind.HeaderRemove, JsonPath.Root) { HeaderName = name };
}
