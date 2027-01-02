using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Kernel.JsonProbe;

/// <summary>One value or property name of a probed document: where it is in the bytes, never what it says.</summary>
internal struct JsonProbeToken
{
    /// <summary>The offset of the first byte (a string's opening quote).</summary>
    public int Start;

    /// <summary>The offset past the last byte (a string's closing quote).</summary>
    public int End;

    /// <summary>The token index past this value's subtree; while a container is open, its parent's index.</summary>
    public int Next;

    /// <summary>The number of elements or properties of a container.</summary>
    public int Count;

    /// <summary>Unused for a property name.</summary>
    public JsonRewriteNodeKind Kind;

    /// <summary>Whether a string or name holds a backslash escape.</summary>
    public bool Escaped;
}
