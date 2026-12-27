using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.ImagesGenerations;

/// <summary>
/// ghc-proxy's image generation and JSON edit schemas (src/ingest/validation/images.ts:9-53) with
/// zod 4 details, context names and the 200-detail cap. Unknown fields stay untouched in the body.
/// </summary>
public static class ImagesRequestValidator
{
    public const int MaximumDetails = 200;
    public const string GenerationContext = "openai.images.generations";
    public const string EditContext = "openai.images.edits";
    private const double MaximumSafeInteger = 9_007_199_254_740_991d;

    public static ImageGenerationRequest ValidateGeneration(JsonRewriteParseResult parsed)
    {
        JsonRewriteNode root = RequireObject(parsed, GenerationContext);
        var issues = new List<ImagesIssue>();
        ValidateOptions(root, issues);
        ValidateRequiredNonEmptyString(root.FindProperty("model"), ["model"], issues);
        if (issues.Count > 0)
        {
            throw ValidationFailure(GenerationContext, issues);
        }

        JsonRewriteNode modelNode = root.FindProperty("model")!;
        _ = root.FindProperty("prompt")!.TryGetString(out string? prompt);
        _ = modelNode.TryGetString(out string? model);
        return new ImageGenerationRequest(
            model!,
            prompt!,
            root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.True },
            modelNode.Start,
            modelNode.End - modelNode.Start,
            parsed.HadBom);
    }

    public static ImageEditRequest ValidateEdit(JsonRewriteParseResult parsed)
    {
        JsonRewriteNode root = RequireObject(parsed, EditContext);
        var issues = new List<ImagesIssue>();
        ValidateOptions(root, issues);
        ValidateEditModel(root, issues);
        var images = new List<ImageReference>();
        ValidateImages(root.FindProperty("images"), issues, images);
        JsonRewriteNode? maskNode = root.FindProperty("mask");
        if (maskNode is not null && maskNode.Kind != JsonRewriteNodeKind.Null)
        {
            ValidateReference(maskNode, ["mask"], issues);
        }

        if (issues.Count > 0)
        {
            throw ValidationFailure(EditContext, issues);
        }

        _ = root.FindProperty("prompt")!.TryGetString(out string? prompt);
        string? model = null;
        int modelStart = 0;
        int modelLength = 0;
        JsonRewriteNode? modelNode = root.FindProperty("model");
        if (modelNode is { Kind: JsonRewriteNodeKind.StringValue })
        {
            _ = modelNode.TryGetString(out model);
            modelStart = modelNode.Start;
            modelLength = modelNode.End - modelNode.Start;
        }

        ImageReference? mask = maskNode is { Kind: JsonRewriteNodeKind.ObjectValue } ? ReadReference(maskNode) : null;
        return new ImageEditRequest(
            model,
            prompt!,
            root.FindProperty("stream") is { Kind: JsonRewriteNodeKind.True },
            images,
            mask,
            modelStart,
            modelLength,
            parsed.HadBom);
    }

    /// <summary>Replaces only the model string token, preserving every other byte and lexeme.</summary>
    internal static ReadOnlyMemory<byte> RewriteModel(
        ReadOnlyMemory<byte> body,
        bool hadBom,
        int valueStart,
        int valueLength,
        string resolvedModel)
    {
        ReadOnlyMemory<byte> slice = hadBom ? body[3..] : body;
        byte[] encoded = JsonRewriteNode.EncodeString(resolvedModel);
        byte[] result = new byte[slice.Length - valueLength + encoded.Length];
        slice.Span[..valueStart].CopyTo(result);
        encoded.CopyTo(result, valueStart);
        slice.Span[(valueStart + valueLength)..].CopyTo(result.AsSpan(valueStart + encoded.Length));
        return result;
    }

    private static void ValidateOptions(JsonRewriteNode root, List<ImagesIssue> issues)
    {
        ValidateRequiredNonEmptyString(root.FindProperty("prompt"), ["prompt"], issues);
        ValidateStream(root, issues);
        ValidateNullableString(root.FindProperty("size"), ["size"], issues);
        ValidateNullableString(root.FindProperty("quality"), ["quality"], issues);
        ValidateNullableInteger(root.FindProperty("n"), ["n"], issues);
        ValidateNullableString(root.FindProperty("background"), ["background"], issues);
        ValidateNullableString(root.FindProperty("output_format"), ["output_format"], issues);
        ValidateNullableInteger(root.FindProperty("output_compression"), ["output_compression"], issues);
        ValidateNullableString(root.FindProperty("moderation"), ["moderation"], issues);
        ValidateNullableInteger(root.FindProperty("partial_images"), ["partial_images"], issues);
        ValidateNullableString(root.FindProperty("response_format"), ["response_format"], issues);
        ValidateNullableString(root.FindProperty("user"), ["user"], issues);
    }

    private static void ValidateReference(JsonRewriteNode node, IReadOnlyList<object> path, List<ImagesIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected object, received {DescribeType(node)}", "object");
            return;
        }

        int before = issues.Count;
        ValidateOptionalNonEmptyReferenceField(node, "image_url", path, issues);
        ValidateOptionalNonEmptyReferenceField(node, "file_id", path, issues);
        if (issues.Count != before)
        {
            return;
        }

        bool hasImageUrl = node.FindProperty("image_url") is not null;
        bool hasFileId = node.FindProperty("file_id") is not null;
        if (hasImageUrl == hasFileId)
        {
            AddIssue(issues, path, "custom", "Provide exactly one of image_url or file_id.");
        }
    }

    private static ImageReference ReadReference(JsonRewriteNode node)
    {
        string? imageUrl = null;
        string? fileId = null;
        JsonRewriteNode? urlNode = node.FindProperty("image_url");
        JsonRewriteNode? fileNode = node.FindProperty("file_id");
        if (urlNode is { Kind: JsonRewriteNodeKind.StringValue })
        {
            _ = urlNode.TryGetString(out imageUrl);
        }

        if (fileNode is { Kind: JsonRewriteNodeKind.StringValue })
        {
            _ = fileNode.TryGetString(out fileId);
        }

        return new ImageReference(imageUrl, fileId);
    }

    private static void ValidateImages(JsonRewriteNode? node, List<ImagesIssue> issues, List<ImageReference> output)
    {
        if (node is null)
        {
            AddIssue(issues, ["images"], "invalid_type", "Invalid input: expected array, received undefined", "array");
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            AddIssue(issues, ["images"], "invalid_type",
                $"Invalid input: expected array, received {DescribeType(node)}", "array");
            return;
        }

        List<JsonRewriteNode> elements = node.Elements ?? [];
        if (elements.Count == 0)
        {
            AddIssue(issues, ["images"], "too_small", "Too small: expected array to have >=1 items");
            return;
        }

        int index = 0;
        foreach (JsonRewriteNode element in elements)
        {
            ValidateReference(element, ["images", index], issues);
            if (element.Kind == JsonRewriteNodeKind.ObjectValue)
            {
                output.Add(ReadReference(element));
            }

            index++;
        }
    }

    private static void ValidateEditModel(JsonRewriteNode root, List<ImagesIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("model");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        ValidateNonEmptyString(node, ["model"], issues);
    }

    private static void ValidateOptionalNonEmptyReferenceField(
        JsonRewriteNode reference,
        string field,
        IReadOnlyList<object> path,
        List<ImagesIssue> issues)
    {
        JsonRewriteNode? node = reference.FindProperty(field);
        if (node is null)
        {
            return;
        }

        ValidateNonEmptyString(node, Append(path, field), issues);
    }

    private static void ValidateRequiredNonEmptyString(
        JsonRewriteNode? node,
        IReadOnlyList<object> path,
        List<ImagesIssue> issues)
    {
        if (node is null)
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected string, received undefined", "string");
            return;
        }

        ValidateNonEmptyString(node, path, issues);
    }

    private static void ValidateNonEmptyString(JsonRewriteNode node, IReadOnlyList<object> path, List<ImagesIssue> issues)
    {
        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
            return;
        }

        if (node.RawSpan().Span.SequenceEqual("\"\""u8))
        {
            AddIssue(issues, path, "too_small", "Too small: expected string to have >=1 characters");
        }
    }

    private static void ValidateNullableString(JsonRewriteNode? node, IReadOnlyList<object> path, List<ImagesIssue> issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            AddIssue(issues, path, "invalid_type",
                $"Invalid input: expected string, received {DescribeType(node)}", "string");
        }
    }

    private static void ValidateNullableInteger(JsonRewriteNode? node, IReadOnlyList<object> path, List<ImagesIssue> issues)
    {
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value) || !double.IsFinite(value))
        {
            string received = node.Kind == JsonRewriteNodeKind.Number ? "Infinity" : DescribeType(node);
            AddIssue(issues, path, "invalid_type", $"Invalid input: expected number, received {received}", "number");
            return;
        }

        if (value != Math.Truncate(value))
        {
            AddIssue(issues, path, "invalid_type", "Invalid input: expected int, received number", "int");
            return;
        }

        if (value > MaximumSafeInteger)
        {
            AddIssue(issues, path, "too_big", "Too big: expected int to be <=9007199254740991");
            return;
        }

        if (value < -MaximumSafeInteger)
        {
            AddIssue(issues, path, "too_small", "Too small: expected int to be >=-9007199254740991");
        }
    }

    private static void ValidateStream(JsonRewriteNode root, List<ImagesIssue> issues)
    {
        JsonRewriteNode? node = root.FindProperty("stream");
        if (node is null || node.Kind == JsonRewriteNodeKind.Null)
        {
            return;
        }

        if (node.Kind is not (JsonRewriteNodeKind.True or JsonRewriteNodeKind.False))
        {
            AddIssue(issues, ["stream"], "invalid_type",
                $"Invalid input: expected boolean, received {DescribeType(node)}", "boolean");
        }
    }

    private static JsonRewriteNode RequireObject(JsonRewriteParseResult parsed, string context)
    {
        if (parsed is not { Success: true })
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest, 400, "The request body must be valid JSON.", Param: "body"));
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw ValidationFailure(context,
                [new ImagesIssue([], "invalid_type", $"Invalid input: expected object, received {DescribeType(root)}", "object")]);
        }

        return root;
    }

    private static List<object> Append(IReadOnlyList<object> path, object segment)
    {
        var result = new List<object>(path.Count + 1);
        result.AddRange(path);
        result.Add(segment);
        return result;
    }

    private static void AddIssue(
        List<ImagesIssue> issues,
        IReadOnlyList<object> path,
        string code,
        string message,
        string? expected = null) =>
        issues.Add(new ImagesIssue(path, code, message, expected));

    private static string DescribeType(JsonRewriteNode? node) =>
        node switch
        {
            null => "undefined",
            { Kind: JsonRewriteNodeKind.ObjectValue } => "object",
            { Kind: JsonRewriteNodeKind.Array } => "array",
            { Kind: JsonRewriteNodeKind.StringValue } => "string",
            { Kind: JsonRewriteNodeKind.Number } => "number",
            { Kind: JsonRewriteNodeKind.True or JsonRewriteNodeKind.False } => "boolean",
            { Kind: JsonRewriteNodeKind.Null } => "null",
            _ => "undefined",
        };

    private static ProxyErrorException ValidationFailure(string context, IReadOnlyList<ImagesIssue> issues) =>
        new(ProxyError.Validation("Invalid request payload", context, FormatIssues(issues)));

    private static List<ProxyErrorDetail> FormatIssues(IReadOnlyList<ImagesIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var details = new List<ProxyErrorDetail>();
        foreach (ImagesIssue issue in issues)
        {
            string pathKey = string.Join('\u001E', issue.Path.Select(static segment =>
                segment is int index ? "#" + index : "$" + segment));
            string key = pathKey + "\u001F" + issue.Message + "\u001F" + issue.Code + "\u001F" + issue.Expected;
            if (!seen.Add(key))
            {
                continue;
            }

            details.Add(new ProxyErrorDetail(issue.Path, issue.Message, issue.Code, issue.Expected));
            if (details.Count >= MaximumDetails)
            {
                details.Add(new ProxyErrorDetail(
                    [],
                    $"Validation issue details truncated at {MaximumDetails} entries.",
                    "too_many_issues"));
                break;
            }
        }

        return details;
    }

    private sealed class ImagesIssue
    {
        public ImagesIssue(IReadOnlyList<object> path, string code, string message, string? expected = null)
        {
            Path = path;
            Code = code;
            Message = message;
            Expected = expected;
        }

        public IReadOnlyList<object> Path { get; }

        public string Code { get; }

        public string Message { get; }

        public string? Expected { get; }
    }
}
