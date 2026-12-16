namespace Ghcp.Platform;

/// <summary>
/// What the local editor installation offers: the version commands to try, in order (empty on Windows,
/// where Node's <c>execFile</c> cannot start <c>code.cmd</c>), and ghc-proxy's <c>package.json</c>
/// candidates, in order, built the same way on every OS.
/// </summary>
public interface IEditorInstallProbe
{
    IReadOnlyList<string> VersionCommands { get; }

    IReadOnlyList<string> PackageJsonCandidates { get; }
}
