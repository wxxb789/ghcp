namespace Ghcp.Platform.Unix;

/// <summary>ghc-proxy's Linux and macOS version commands, in order (<c>vscode-client.ts</c>).</summary>
public sealed class UnixEditorInstallProbe : IEditorInstallProbe
{
    public UnixEditorInstallProbe(IPlatformEnvironment environment)
    {
        PackageJsonCandidates = EditorInstallCandidates.Build(environment);
    }

    public IReadOnlyList<string> VersionCommands { get; } = ["code", "code-insiders"];

    public IReadOnlyList<string> PackageJsonCandidates { get; }
}
