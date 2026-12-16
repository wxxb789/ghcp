using System.Diagnostics;

namespace Ghcp.Platform.Windows;

public sealed class WindowsExternalProcessLauncher : IExternalProcessLauncher
{
    private readonly IPlatformEnvironment _environment;
    private readonly TimeProvider _timeProvider;

    public WindowsExternalProcessLauncher(IPlatformEnvironment environment, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _environment = environment;
        _timeProvider = timeProvider;
    }

    public static ProcessStartInfo BuildOpenUrlStartInfo(Uri url)
    {
        OpenUrlValidation.Validate(url);
        return new ProcessStartInfo(url.AbsoluteUri)
        {
            UseShellExecute = true,
        };
    }

    public void OpenUrl(Uri url)
    {
        ProcessStartInfo startInfo = BuildOpenUrlStartInfo(url);
        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("Failed to launch browser for URL.");
        }
    }

    public Task<ExternalProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken) =>
        ChildProcessRunner.RunAsync(
            _environment,
            _timeProvider,
            ChildProcessRules.Windows,
            fileName,
            arguments,
            deadline,
            cancellationToken);
}
