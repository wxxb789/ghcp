namespace Ghcp.Platform.Windows;

/// <summary>
/// No version command on Windows: ghc-proxy's list starts with <c>code.cmd</c>, which Node's
/// <c>execFile</c> refuses without a shell (EINVAL), and the extensionless <c>code</c> is a shell script,
/// so under Node the command probe never yields a value on Windows (operator decision 2026-12-16).
/// The package.json candidates are the same list as every other OS.
/// </summary>
public sealed class WindowsEditorInstallProbe : IEditorInstallProbe
{
    public WindowsEditorInstallProbe(IPlatformEnvironment environment)
    {
        PackageJsonCandidates = EditorInstallCandidates.Build(environment);
    }

    public IReadOnlyList<string> VersionCommands { get; } = [];

    public IReadOnlyList<string> PackageJsonCandidates { get; }
}
