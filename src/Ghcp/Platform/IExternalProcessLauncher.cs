namespace Ghcp.Platform;

public interface IExternalProcessLauncher
{
    void OpenUrl(Uri url);

    /// <summary>
    /// Runs <paramref name="fileName"/> without a shell, capturing stdout up to
    /// <see cref="ChildProcessRunner.MaximumStdoutBytes"/> and killing the process tree when
    /// <paramref name="deadline"/> (measured with the injected <see cref="TimeProvider"/>) or the caller's
    /// token expires. If the root was still running, the launcher waits up to
    /// <see cref="ChildProcessRunner.KillGrace"/> for the root to exit and the inherited pipes to drain
    /// after the synchronous kill returns. The grace does not bound the kill call itself. If the root
    /// had already exited, the launcher does not wait for pipes held open by descendants.
    /// Unix resolves a bare name onto <c>PATH</c> and needs the execute bit. Windows never searches <c>PATH</c>:
    /// it accepts only a fully qualified, existing regular <c>.exe</c> drive path with no
    /// command-metacharacter, control character, trailing dot/space or stream colon, and passes arguments
    /// only through <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>.
    /// </summary>
    Task<ExternalProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken);
}
