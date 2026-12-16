using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Platform;
using Ghcp.Platform.Linux;
using Ghcp.Platform.MacOs;
using Ghcp.Platform.Unix;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

/// <summary>
/// The editor-version resolution on the current OS: Windows starts no version command and reads
/// package.json under an injected root; Unix finds a <c>0755</c> <c>code</c> on an injected PATH.
/// </summary>
public sealed class EditorVersionPlatformTests
{
    [Test, Timeout(10_000)]
    public async Task ResolutionTakesTheOperatingSystemsLocalProbe(CancellationToken ct)
    {
        var environment = new ConfigPlatformEnvironment();
        string directory = Path.Combine(Path.GetTempPath(), "ghcp-editor-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            if (OperatingSystem.IsWindows())
            {
                string candidateDirectory = Path.Combine(
                    directory,
                    "Programs",
                    "Microsoft VS Code",
                    "resources",
                    "app");
                Directory.CreateDirectory(candidateDirectory);
                File.WriteAllText(Path.Combine(candidateDirectory, "package.json"), """{"version":"9.8.7"}""");
                environment.Vars["LOCALAPPDATA"] = directory;

                var probe = new WindowsEditorInstallProbe(environment);
                var launcher = new EditorVersionLauncherDouble(_ =>
                    throw new InvalidOperationException("Windows must not start a version command"));
                var resolver = new EditorVersionResolver(
                    "off",
                    localProbeEnabled: true,
                    new EditorVersionHttpFactory(new EditorVersionDelegateHandler((_, _) =>
                        throw new InvalidOperationException("the remote probe is off"))),
                    probe,
                    launcher,
                    TimeProvider.System);

                await Assert.That(probe.VersionCommands.Count).IsEqualTo(0);
                await Assert.That(await resolver.ResolveAsync(ct)).IsEqualTo("9.8.7");
                await Assert.That(launcher.CallCount).IsEqualTo(0);
            }
            else
            {
                string script = Path.Combine(directory, "code");
                File.WriteAllText(script, "#!/bin/sh\necho 9.8.7\n");
                File.SetUnixFileMode(
                    script,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                environment.Vars["PATH"] = directory;

                IExternalProcessLauncher launcher = OperatingSystem.IsMacOS()
                    ? new MacOsExternalProcessLauncher(environment, TimeProvider.System)
                    : new LinuxExternalProcessLauncher(environment, TimeProvider.System);
                var resolver = new EditorVersionResolver(
                    "off",
                    localProbeEnabled: true,
                    new EditorVersionHttpFactory(new EditorVersionDelegateHandler((_, _) =>
                        throw new InvalidOperationException("the remote probe is off"))),
                    new UnixEditorInstallProbe(environment),
                    launcher,
                    TimeProvider.System);

                await Assert.That(await resolver.ResolveAsync(ct)).IsEqualTo("9.8.7");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
