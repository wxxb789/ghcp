using Ghcp.Features.ImagesGenerations;

namespace Ghcp.Features.ImagesEdits;

/// <summary>The parsed and validated multipart edit: ordered parts, original boundary and rewritten model.</summary>
public sealed class ImagesMultipartForm : ImagesHandler.IImagesMultipartRequest
{
    public required string Boundary { get; init; }

    public required string ContentType { get; init; }

    public required List<ImagesMultipartPart> Parts { get; init; }

    public string? Model { get; set; }

    public bool Stream { get; set; }

    public void RewriteModel(string resolvedModel) => ImagesMultipartCodec.RewriteModel(this, resolvedModel);

    public ReadOnlyMemory<byte> Serialize() => ImagesMultipartCodec.Serialize(this);
}
