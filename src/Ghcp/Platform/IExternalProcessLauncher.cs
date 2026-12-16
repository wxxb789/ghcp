namespace Ghcp.Platform;

public interface IExternalProcessLauncher
{
    void OpenUrl(Uri url);

    /// <summary>
    /// Runs <paramref name="fileName"/> (resolved onto <c>PATH</c> when bare; Unix needs the execute bit)
    /// without a shell, capturing stdout up to <see cref="ChildProcessRunner.MaximumStdoutBytes"/> and
    /// killing the process tree when <paramref name="deadline"/> (measured with the injected
    /// <see cref="TimeProvider"/>) or the caller's token expires. Windows starts only a `.exe` target.
    /// </summary>
    Task<ExternalProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken);
}
