namespace Ghcp.Features.ImagesEdits;

/// <summary>One ordered multipart part: a text value or a file with filename, content type and exact bytes.</summary>
public sealed record ImagesMultipartPart(
    string Name,
    string? Text,
    string? FileName,
    string? ContentType,
    byte[]? Bytes)
{
    public bool IsFile => Bytes is not null;

    public static ImagesMultipartPart TextPart(string name, string text) =>
        new(name, text, null, null, null);

    public static ImagesMultipartPart FilePart(string name, string? fileName, string? contentType, byte[] bytes) =>
        new(name, null, fileName, contentType, bytes);
}
