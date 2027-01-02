using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Kernel.JsonProbe;

/// <summary>One property of a probed object.</summary>
internal readonly struct JsonProbeProperty
{
    private readonly JsonProbeDocument _document;
    private readonly int _name;

    internal JsonProbeProperty(JsonProbeDocument document, int name)
    {
        _document = document;
        _name = name;
    }

    public JsonProbeValue Value => new(_document, _name + 1);

    /// <summary>Whether the decoded name equals the ASCII <paramref name="expected"/>.</summary>
    public bool NameIs(ReadOnlySpan<byte> expected)
    {
        ReadOnlySpan<byte> content = _document.Raw(_name)[1..^1];
        return _document.Token(_name).Escaped
            ? JsonStringProbe.Matches(content, expected)
            : content.SequenceEqual(expected);
    }
}
