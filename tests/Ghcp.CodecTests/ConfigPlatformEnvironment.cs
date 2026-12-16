using Ghcp.Features.GhcpConfiguration;
using Ghcp.Platform;

namespace Ghcp.CodecTests;

public sealed class ConfigPlatformEnvironment : IPlatformEnvironment
{
    public Dictionary<string, string> Vars { get; } = new(StringComparer.Ordinal);

    public bool IsInteractiveTerminal { get; init; }

    public bool IsStandardOutputTerminal { get; init; }

    public bool IsWindowsHost { get; init; }

    public string? GetVariable(string name) => Vars.TryGetValue(name, out string? value) ? value : null;

    public string GetHomeDirectory() => Path.GetTempPath();

    public string GetLocalAppDataDirectory() => Path.GetTempPath();
}
