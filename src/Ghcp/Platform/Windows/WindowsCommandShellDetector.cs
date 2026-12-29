using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed class WindowsCommandShellDetector(IPlatformEnvironment environment) : ICommandShellDetector
{
    public CommandShell Detect() =>
        CommandShellResolver.Resolve(isWindows: true, environment.GetVariable, WindowsParentProcessName.Read);
}
