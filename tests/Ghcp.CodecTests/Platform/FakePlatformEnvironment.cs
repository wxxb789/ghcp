using Ghcp.Platform;

namespace Ghcp.CodecTests.Platform;

internal sealed class FakePlatformEnvironment : IPlatformEnvironment
{
    private readonly string _home;
    private readonly string _localAppData;
    private readonly Dictionary<string, string> _vars;

    public FakePlatformEnvironment(string home, string localAppData = "", Dictionary<string, string>? vars = null)
    {
        _home = home;
        _localAppData = localAppData;
        _vars = vars ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public string? GetVariable(string name) => _vars.TryGetValue(name, out string? value) ? value : null;

    public string GetHomeDirectory() => _home;

    public string GetLocalAppDataDirectory() => _localAppData;

    public bool IsInteractiveTerminal => false;

    public bool IsStandardOutputTerminal => false;

    public bool IsWindowsHost => false;
}
