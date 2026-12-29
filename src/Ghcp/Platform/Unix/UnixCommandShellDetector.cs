namespace Ghcp.Platform.Unix;

internal sealed class UnixCommandShellDetector(IPlatformEnvironment environment) : ICommandShellDetector
{
    public CommandShell Detect() =>
        CommandShellResolver.Resolve(isWindows: false, environment.GetVariable, getParentProcessName: null);
}
