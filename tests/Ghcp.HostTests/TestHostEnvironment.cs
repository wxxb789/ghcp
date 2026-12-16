using Ghcp.Platform;

namespace Ghcp.HostTests;

public sealed class TestHostEnvironment : IPlatformEnvironment
{
    private readonly string _home;
    private readonly Dictionary<string, string> _vars;

    public TestHostEnvironment(string home, Dictionary<string, string>? vars = null)
    {
        _home = home;
        _vars = vars ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public string? GetVariable(string name) => _vars.TryGetValue(name, out string? value) ? value : null;

    public string GetHomeDirectory() => _home;

    public string GetLocalAppDataDirectory() => _home;
}
