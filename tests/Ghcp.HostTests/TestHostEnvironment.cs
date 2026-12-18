using Ghcp.Platform;

namespace Ghcp.HostTests;

public sealed class TestHostEnvironment : IPlatformEnvironment
{
    private readonly string _home;
    private readonly Dictionary<string, string> _vars;
    private readonly bool _isInteractiveTerminal;
    private readonly bool _isStandardOutputTerminal;
    private readonly bool _isWindowsHost;

    public TestHostEnvironment(
        string home,
        Dictionary<string, string>? vars = null,
        bool isInteractiveTerminal = false,
        bool isStandardOutputTerminal = false,
        bool isWindowsHost = false)
    {
        _home = home;
        _vars = vars is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(vars, StringComparer.Ordinal);
        // Every HostTest runs the editor-version probe against the fixture host, never the product's
        // AUR default; a case that must not probe at all sets `GHCP_EDITOR_VERSION_URL=off`.
        _vars.TryAdd("GHCP_EDITOR_VERSION_URL", HostFixture.EditorVersionUrl);
        _isInteractiveTerminal = isInteractiveTerminal;
        _isStandardOutputTerminal = isStandardOutputTerminal;
        _isWindowsHost = isWindowsHost;
    }

    public string? GetVariable(string name) => _vars.TryGetValue(name, out string? value) ? value : null;

    public string GetHomeDirectory() => _home;

    public string GetLocalAppDataDirectory() => _home;

    public bool IsInteractiveTerminal => _isInteractiveTerminal;

    public bool IsStandardOutputTerminal => _isStandardOutputTerminal;

    public bool IsWindowsHost => _isWindowsHost;
}
