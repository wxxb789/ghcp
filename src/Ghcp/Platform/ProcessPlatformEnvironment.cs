namespace Ghcp.Platform;

public sealed class ProcessPlatformEnvironment : IPlatformEnvironment
{
    private readonly Func<bool> _isInputRedirected;
    private readonly Func<bool> _isErrorRedirected;

    public static ProcessPlatformEnvironment Instance { get; } = new(
        ProbeInputRedirected,
        ProbeErrorRedirected);

    public ProcessPlatformEnvironment(Func<bool> isInputRedirected, Func<bool> isErrorRedirected)
    {
        ArgumentNullException.ThrowIfNull(isInputRedirected);
        ArgumentNullException.ThrowIfNull(isErrorRedirected);
        _isInputRedirected = isInputRedirected;
        _isErrorRedirected = isErrorRedirected;
    }

    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string GetHomeDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string GetLocalAppDataDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public bool IsInteractiveTerminal => IsInteractive(_isInputRedirected(), _isErrorRedirected());

    internal static bool ProbeInputRedirected() => Console.IsInputRedirected;

    internal static bool ProbeErrorRedirected() => Console.IsErrorRedirected;

    public static bool IsInteractive(bool isInputRedirected, bool isErrorRedirected) =>
        !(isInputRedirected && isErrorRedirected);
}
