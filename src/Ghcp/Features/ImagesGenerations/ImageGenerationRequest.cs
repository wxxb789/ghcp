namespace Ghcp.Features.ImagesGenerations;

/// <summary>A validated JSON image generation request plus the raw model value span for rewriting.</summary>
public sealed class ImageGenerationRequest
{
    public ImageGenerationRequest(
        string model,
        string prompt,
        bool stream,
        int modelValueStart,
        int modelValueLength,
        bool hadBom)
    {
        Model = model;
        Prompt = prompt;
        Stream = stream;
        ModelValueStart = modelValueStart;
        ModelValueLength = modelValueLength;
        HadBom = hadBom;
    }

    public string Model { get; }

    public string Prompt { get; }

    public bool Stream { get; }

    public int ModelValueStart { get; }

    public int ModelValueLength { get; }

    public bool HadBom { get; }
}
