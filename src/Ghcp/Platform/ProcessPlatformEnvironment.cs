namespace Ghcp.Platform;

public sealed class ProcessPlatformEnvironment : IPlatformEnvironment
{
    private readonly Func<bool> _isInputRedirected;
    private readonly Func<bool> _isErrorRedirected;
    private readonly Func<bool> _isOutputRedirected;

    public static ProcessPlatformEnvironment Instance { get; } = new(
        static () => Console.IsInputRedirected,
        static () => Console.IsErrorRedirected,
        static () => Console.IsOutputRedirected);

    public ProcessPlatformEnvironment(
        Func<bool> isInputRedirected,
        Func<bool> isErrorRedirected,
        Func<bool>? isOutputRedirected = null)
    {
        ArgumentNullException.ThrowIfNull(isInputRedirected);
        ArgumentNullException.ThrowIfNull(isErrorRedirected);
        _isInputRedirected = isInputRedirected;
        _isErrorRedirected = isErrorRedirected;
        _isOutputRedirected = isOutputRedirected ?? (static () => Console.IsOutputRedirected);
    }

    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string GetHomeDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string GetLocalAppDataDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public bool IsInteractiveTerminal => IsInteractive(_isInputRedirected(), _isErrorRedirected());

    public bool IsStandardOutputTerminal => !_isOutputRedirected();

    public bool IsWindowsHost => OperatingSystem.IsWindows();

    public static bool IsInteractive(bool isInputRedirected, bool isErrorRedirected) =>
        !(isInputRedirected && isErrorRedirected);
}
