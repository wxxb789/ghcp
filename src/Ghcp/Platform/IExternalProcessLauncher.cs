namespace Ghcp.Platform;

public interface IExternalProcessLauncher
{
    void OpenUrl(Uri url);

    /// <summary>
    /// Runs <paramref name="fileName"/> without a shell, capturing stdout up to
    /// <see cref="ChildProcessRunner.MaximumStdoutBytes"/> and killing the process tree when
    /// <paramref name="deadline"/> (measured with the injected <see cref="TimeProvider"/>) or the caller's
    /// token expires. The returned task completes by <c>deadline + <see cref="ChildProcessRunner.KillGrace"/></c>
    /// (or <c>cancellation + KillGrace</c>): after the kill it waits for the root and the inherited pipes only
    /// for that grace, because a descendant which escaped the parent-PID walk keeps them open until it exits.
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
