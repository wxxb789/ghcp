using Ghcp.Platform;

namespace Ghcp.CodecTests;

/// <summary>Records every command the local probe runs and answers with a test function.</summary>
public sealed class EditorVersionLauncherDouble : IExternalProcessLauncher
{
    private readonly Func<string, Task<ExternalProcessResult>> _run;
    private readonly List<string> _commands = [];

    public EditorVersionLauncherDouble(Func<string, Task<ExternalProcessResult>> run)
    {
        _run = run;
    }

    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_commands)
            {
                return _commands.ToArray();
            }
        }
    }

    public int CallCount
    {
        get
        {
            lock (_commands)
            {
                return _commands.Count;
            }
        }
    }

    public void OpenUrl(Uri url) => throw new NotSupportedException("the probe never opens a browser");

    public Task<ExternalProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken)
    {
        lock (_commands)
        {
            _commands.Add(fileName);
        }

        return _run(fileName);
    }
}
