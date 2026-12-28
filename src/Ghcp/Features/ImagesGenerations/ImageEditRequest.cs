namespace Ghcp.Features.ImagesGenerations;

/// <summary>A validated JSON image edit request; a missing or null model skips admission and rewrite.</summary>
public sealed class ImageEditRequest
{
    public ImageEditRequest(
        string? model,
        string prompt,
        bool stream,
        IReadOnlyList<ImageReference> images,
        ImageReference? mask,
        int modelValueStart,
        int modelValueLength,
        bool hadBom)
    {
        Model = model;
        Prompt = prompt;
        Stream = stream;
        Images = images;
        Mask = mask;
        ModelValueStart = modelValueStart;
        ModelValueLength = modelValueLength;
        HadBom = hadBom;
    }

    public string? Model { get; }

    public string Prompt { get; }

    public bool Stream { get; }

    public IReadOnlyList<ImageReference> Images { get; }

    public ImageReference? Mask { get; }

    public int ModelValueStart { get; }

    public int ModelValueLength { get; }

    public bool HadBom { get; }
}
