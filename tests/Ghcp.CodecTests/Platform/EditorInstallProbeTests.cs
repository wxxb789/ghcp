using Ghcp.Platform;
using Ghcp.Platform.Unix;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

public sealed class EditorInstallProbeTests
{
    [Test]
    public async Task VersionCommandsAndCandidatesFollowTheOsBranchAndTheInjectedEnvironment()
    {
        var environment = new ConfigPlatformEnvironment();
        environment.Vars["LOCALAPPDATA"] = Path.Combine(Path.GetTempPath(), "localappdata");
        environment.Vars["PROGRAMFILES"] = Path.Combine(Path.GetTempPath(), "programfiles");
        environment.Vars["PROGRAMFILES(X86)"] = Path.Combine(Path.GetTempPath(), "programfiles-x86");

        IEditorInstallProbe probe = OperatingSystem.IsWindows()
            ? new WindowsEditorInstallProbe(environment)
            : new UnixEditorInstallProbe(environment);

        string[] expectedCommands = OperatingSystem.IsWindows()
            ? []
            : ["code", "code-insiders"];
        await Assert.That(string.Join(",", probe.VersionCommands)).IsEqualTo(string.Join(",", expectedCommands));

        await Assert.That(string.Join("\n", probe.PackageJsonCandidates))
            .IsEqualTo(string.Join("\n", ExpectedCandidates(environment)));
    }

    private static List<string> ExpectedCandidates(ConfigPlatformEnvironment environment)
    {
        string home = environment.GetHomeDirectory();
        var candidates = new List<string>
        {
            "/usr/share/code/resources/app/package.json",
            "/usr/share/code-insiders/resources/app/package.json",
            "/var/lib/flatpak/app/com.visualstudio.code/current/active/files/extra/vscode/resources/app/package.json",
            "/Applications/Visual Studio Code.app/Contents/Resources/app/package.json",
            "/Applications/Visual Studio Code - Insiders.app/Contents/Resources/app/package.json",
            Path.Join(home, "Applications", "Visual Studio Code.app", "Contents", "Resources", "app", "package.json"),
            Path.Join(home, "Applications", "Visual Studio Code - Insiders.app", "Contents", "Resources", "app", "package.json"),
        };

        foreach (string variable in new[] { "LOCALAPPDATA", "PROGRAMFILES", "PROGRAMFILES(X86)" })
        {
            string root = environment.GetVariable(variable)!;
            candidates.Add(Path.Join(root, "Programs", "Microsoft VS Code", "resources", "app", "package.json"));
            candidates.Add(Path.Join(root, "Programs", "Microsoft VS Code Insiders", "resources", "app", "package.json"));
            candidates.Add(Path.Join(root, "Microsoft VS Code", "resources", "app", "package.json"));
            candidates.Add(Path.Join(root, "Microsoft VS Code Insiders", "resources", "app", "package.json"));
        }

        return candidates;
    }
}
