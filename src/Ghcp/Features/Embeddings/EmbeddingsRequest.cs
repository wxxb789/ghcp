namespace Ghcp.Features.Embeddings;

/// <summary>The validated embeddings request: model plus the location of a string input for normalization.</summary>
public sealed class EmbeddingsRequest
{
    public EmbeddingsRequest(
        string model,
        bool inputIsString,
        int inputValueStart,
        int inputValueLength,
        bool hadBom)
    {
        Model = model;
        InputIsString = inputIsString;
        InputValueStart = inputValueStart;
        InputValueLength = inputValueLength;
        HadBom = hadBom;
    }

    public string Model { get; }

    public bool InputIsString { get; }

    public int InputValueStart { get; }

    public int InputValueLength { get; }

    public bool HadBom { get; }
}
