using System.Diagnostics;
using System.Text;

namespace Ghcp.Platform;

/// <summary>
/// The one child-process runner behind <see cref="IExternalProcessLauncher.RunAsync"/>: no shell, no window,
/// stdin closed, stdout capped, and the tree killed at the deadline. On Unix a bare name resolves onto
/// <c>PATH</c> with the execute-bit rule <c>execvp</c> uses; Windows validates its target path directly
/// and never searches <c>PATH</c>.
/// </summary>
public static class ChildProcessRunner
{
    /// <summary>Captured stdout cap (the probe parses one line; a status stream must not grow without bound).</summary>
    public const int MaximumStdoutBytes = 64 * 1024;

    /// <summary>
    /// Upper bound on the post-kill wait for the root and the inherited pipes. <see cref="Process.Kill(bool)"/>
    /// returns before the tree is gone, and a descendant that escaped the parent-PID walk keeps the inherited
    /// pipes open for its whole lifetime. A run therefore returns by <c>deadline + KillGrace</c>, and by
    /// <c>caller cancellation + KillGrace</c>.
    /// </summary>
    public static readonly TimeSpan KillGrace = TimeSpan.FromSeconds(2);

    internal static async Task<ExternalProcessResult> RunFromPathAsync(
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        string executable = ResolveExecutable(environment, fileName);
        return await RunAsync(BuildStartInfo(executable, arguments), timeProvider, deadline, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static ProcessStartInfo BuildStartInfo(string executable, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        ArgumentNullException.ThrowIfNull(arguments);

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    internal static async Task<ExternalProcessResult> RunAsync(
        ProcessStartInfo startInfo,
        TimeProvider timeProvider,
        TimeSpan deadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(timeProvider);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"failed to start {Path.GetFileName(startInfo.FileName)}");
        }

        // Closed stdin matches execFile: a child that prompts must see EOF, not a console handle.
        process.StandardInput.Close();

        using var deadlineSource = new CancellationTokenSource(deadline, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadlineSource.Token, cancellationToken);
        using var drains = new CancellationTokenSource();

        var standardOutput = new StringBuilder();
        Task stdoutTask = ReadCappedAsync(process.StandardOutput, standardOutput, drains.Token);
        Task stderrTask = DrainAsync(process.StandardError, drains.Token);
        Task waitForExit = process.WaitForExitAsync(CancellationToken.None);
        try
        {
            await Task.WhenAll(waitForExit, stdoutTask, stderrTask)
                .WaitAsync(linked.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Kill returns before the tree is gone (and on Windows the root is dead by the time it
            // does), so whether the root was running at the deadline must be read before the kill.
            bool rootWasRunning = !waitForExit.IsCompleted;
            KillTree(process);
            if (rootWasRunning)
            {
                // The killed tree releases the inherited pipes as it exits; wait for that, but bounded:
                // an orphaned descendant outside the kill holds the pipes for its whole lifetime.
                try
                {
                    await Task.WhenAll(waitForExit, stdoutTask, stderrTask)
                        .WaitAsync(KillGrace, timeProvider, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                }
            }

            // Abandon reads still blocked on a descendant that outlived the kill: cancelling their
            // token completes both drains, which swallow cancellation and disposed-stream errors.
            drains.Cancel();

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new ExternalProcessResult(
                Snapshot(standardOutput),
                waitForExit.IsCompletedSuccessfully ? process.ExitCode : -1,
                TimedOut: true);
        }

        return new ExternalProcessResult(Snapshot(standardOutput), process.ExitCode, TimedOut: false);
    }

    private static string ResolveExecutable(
        IPlatformEnvironment environment,
        string fileName)
    {
        if (Path.IsPathRooted(fileName))
        {
            return fileName;
        }

        string? searchPath = environment.GetVariable("PATH");
        if (!string.IsNullOrEmpty(searchPath))
        {
            foreach (string entry in searchPath.Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string directory = entry.Trim('"');
                if (directory.Length == 0)
                {
                    continue;
                }

                string candidate = Path.Join(directory, fileName);
                if (File.Exists(candidate) && HasExecuteBit(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException($"{fileName} was not found on PATH");
    }

    // execvp skips a PATH hit the caller may not execute instead of failing the whole lookup.
    private static bool HasExecuteBit(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        UnixFileMode mode;
        try
        {
            mode = File.GetUnixFileMode(path);
        }
        catch (IOException)
        {
            return false;
        }

        return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }

    private static async Task ReadCappedAsync(
        StreamReader reader,
        StringBuilder builder,
        CancellationToken cancellationToken)
    {
        var buffer = new char[8192];
        try
        {
            while (true)
            {
                int read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                lock (builder)
                {
                    int available = MaximumStdoutBytes - builder.Length;
                    if (available > 0)
                    {
                        builder.Append(buffer, 0, Math.Min(read, available));
                    }
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }

    private static async Task DrainAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[8192];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }

    private static string Snapshot(StringBuilder builder)
    {
        lock (builder)
        {
            return builder.ToString();
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (NotSupportedException)
        {
        }
    }
}
