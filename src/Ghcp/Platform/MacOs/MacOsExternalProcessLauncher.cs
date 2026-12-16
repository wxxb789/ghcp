using System.Diagnostics;

namespace Ghcp.Platform.MacOs;

public sealed class MacOsExternalProcessLauncher : IExternalProcessLauncher
{
    private readonly IPlatformEnvironment _environment;
    private readonly TimeProvider _timeProvider;

    public MacOsExternalProcessLauncher(IPlatformEnvironment environment, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _environment = environment;
        _timeProvider = timeProvider;
    }

    public static ProcessStartInfo BuildOpenUrlStartInfo(Uri url)
    {
        OpenUrlValidation.Validate(url);
        var startInfo = new ProcessStartInfo("open")
        {
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(url.AbsoluteUri);
        return startInfo;
    }

    public void OpenUrl(Uri url)
    {
        ProcessStartInfo startInfo = BuildOpenUrlStartInfo(url);
        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("Failed to start open.");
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
            refuseBatchFiles: false,
            fileName,
            arguments,
            deadline,
            cancellationToken);
}
