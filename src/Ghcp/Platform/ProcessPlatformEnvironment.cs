namespace Ghcp.Platform;

public sealed class ProcessPlatformEnvironment : IPlatformEnvironment
{
    public static ProcessPlatformEnvironment Instance { get; } = new();

    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string GetHomeDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string GetLocalAppDataDirectory() =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public bool IsInteractiveTerminal => IsInteractive(Console.IsInputRedirected, Console.IsErrorRedirected);

    public static bool IsInteractive(bool isInputRedirected, bool isErrorRedirected) =>
        !(isInputRedirected && isErrorRedirected);
}
