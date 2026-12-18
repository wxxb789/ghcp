using Ghcp.Platform;

namespace Ghcp.CodecTests;

/// <summary>A probe double: the resolver only reads these two ordered lists.</summary>
public sealed class EditorVersionProbeDouble : IEditorInstallProbe
{
    public IReadOnlyList<string> VersionCommands { get; init; } = [];

    public IReadOnlyList<string> PackageJsonCandidates { get; init; } = [];
}
