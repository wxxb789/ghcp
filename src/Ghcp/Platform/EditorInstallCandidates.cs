namespace Ghcp.Platform;

/// <summary>
/// ghc-proxy v0.12.6 <c>vscode-client.ts</c> <c>getVSCodePackageJsonCandidates</c>: seven fixed install
/// paths (Linux, flatpak, macOS) plus, for each Windows root variable that is set, four more. The list is
/// built identically on every OS; a root that is unset contributes nothing, and duplicates collapse in
/// first-seen order, as with the reference's <c>Set</c>.
/// </summary>
public static class EditorInstallCandidates
{
    private static readonly string[] WindowsRootVariables =
    [
        "LOCALAPPDATA",
        "PROGRAMFILES",
        "PROGRAMFILES(X86)",
    ];

    private static readonly string[][] WindowsRelativeSegments =
    [
        ["Programs", "Microsoft VS Code", "resources", "app", "package.json"],
        ["Programs", "Microsoft VS Code Insiders", "resources", "app", "package.json"],
        ["Microsoft VS Code", "resources", "app", "package.json"],
        ["Microsoft VS Code Insiders", "resources", "app", "package.json"],
    ];

    public static IReadOnlyList<string> Build(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<string>();

        Add(candidates, seen, "/usr/share/code/resources/app/package.json");
        Add(candidates, seen, "/usr/share/code-insiders/resources/app/package.json");
        Add(
            candidates,
            seen,
            "/var/lib/flatpak/app/com.visualstudio.code/current/active/files/extra/vscode/resources/app/package.json");
        Add(candidates, seen, "/Applications/Visual Studio Code.app/Contents/Resources/app/package.json");
        Add(candidates, seen, "/Applications/Visual Studio Code - Insiders.app/Contents/Resources/app/package.json");

        string home = environment.GetHomeDirectory();
        Add(
            candidates,
            seen,
            Path.Join(home, "Applications", "Visual Studio Code.app", "Contents", "Resources", "app", "package.json"));
        Add(
            candidates,
            seen,
            Path.Join(
                home,
                "Applications",
                "Visual Studio Code - Insiders.app",
                "Contents",
                "Resources",
                "app",
                "package.json"));

        foreach (string variable in WindowsRootVariables)
        {
            string? root = environment.GetVariable(variable);
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            foreach (string[] relativeSegments in WindowsRelativeSegments)
            {
                Add(candidates, seen, Path.Join([root, .. relativeSegments]));
            }
        }

        return candidates;
    }

    private static void Add(List<string> candidates, HashSet<string> seen, string candidate)
    {
        if (seen.Add(candidate))
        {
            candidates.Add(candidate);
        }
    }
}
