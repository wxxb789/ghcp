namespace Ghcp.Features.ImagesGenerations;

/// <summary>One validated image reference: exactly one of image_url or file_id is set.</summary>
public sealed class ImageReference
{
    public ImageReference(string? imageUrl, string? fileId)
    {
        ImageUrl = imageUrl;
        FileId = fileId;
    }

    public string? ImageUrl { get; }

    public string? FileId { get; }
}
