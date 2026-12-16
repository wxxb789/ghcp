namespace Ghcp.Platform;

public interface IPlatformEnvironment
{
    string? GetVariable(string name);

    string GetHomeDirectory();

    string GetLocalAppDataDirectory();

    bool IsInteractiveTerminal => false;
}
