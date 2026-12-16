using Ghcp.Platform;

namespace Ghcp.HostTests;

public sealed class TestHostEnvironment : IPlatformEnvironment
{
    private readonly string _home;
    private readonly Dictionary<string, string> _vars;
    private readonly bool _isInteractiveTerminal;

    public TestHostEnvironment(string home, Dictionary<string, string>? vars = null, bool isInteractiveTerminal = false)
    {
        _home = home;
        _vars = vars ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _isInteractiveTerminal = isInteractiveTerminal;
    }

    public string? GetVariable(string name) => _vars.TryGetValue(name, out string? value) ? value : null;

    public string GetHomeDirectory() => _home;

    public string GetLocalAppDataDirectory() => _home;

    public bool IsInteractiveTerminal => _isInteractiveTerminal;
}
