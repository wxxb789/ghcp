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
            KillTree(process);
            if (waitForExit.IsCompletedSuccessfully)
            {
                // The parent had already exited; cancel the reads so a descendant that outlives
                // the deadline cannot keep the call waiting.
                drains.Cancel();
            }
            else
            {
                // Kill returns before descendants stop. Their inherited pipes reach EOF only once
                // the killed tree has exited, so wait for both the root and the drains.
                await waitForExit.ConfigureAwait(false);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new ExternalProcessResult(Snapshot(standardOutput), process.ExitCode, TimedOut: true);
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
