using System.Diagnostics;
using System.Text;

namespace Ghcp.Platform;

/// <summary>
/// The one child-process runner behind <see cref="IExternalProcessLauncher.RunAsync"/>: no shell, no window,
/// stdin closed, stdout capped, and the tree killed at the deadline. ghc-proxy's <c>execFile</c> equivalent:
/// Node refuses to start a batch file without a shell (EINVAL, CVE-2024-27980), so Windows refuses
/// <c>.cmd</c>/<c>.bat</c> instead of ever spawning one.
/// </summary>
public static class ChildProcessRunner
{
    /// <summary>Captured stdout cap (the probe parses one line; a status stream must not grow without bound).</summary>
    public const int MaximumStdoutBytes = 64 * 1024;

    public static async Task<ExternalProcessResult> RunAsync(
        IPlatformEnvironment environment,
        TimeProvider timeProvider,
        ChildProcessRules rules,
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        if (rules.RefuseBatchFiles
            && (IsBatchFile(fileName)))
        {
            throw new ArgumentException(
                "refusing to start a batch file without a shell",
                nameof(fileName));
        }

        string executable = ResolveExecutable(environment, rules.RequireExecutableBit, fileName);

        if (rules.RefuseBatchFiles && IsBatchFile(executable))
        {
            throw new ArgumentException(
                "refusing to start a batch file without a shell",
                nameof(fileName));
        }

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

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"failed to start {Path.GetFileName(executable)}");
        }

        // Closed stdin matches execFile: a child that prompts must see EOF, not a console handle.
        process.StandardInput.Close();

        Task<string> standardOutput = ReadCappedAsync(process.StandardOutput);
        Task standardError = DrainAsync(process.StandardError);

        using var deadlineSource = new CancellationTokenSource(deadline, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadlineSource.Token, cancellationToken);
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            string partialOutput = await standardOutput.ConfigureAwait(false);
            await standardError.ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new ExternalProcessResult(partialOutput, process.ExitCode, TimedOut: true);
        }

        string output = await standardOutput.ConfigureAwait(false);
        await standardError.ConfigureAwait(false);

        return new ExternalProcessResult(output, process.ExitCode, TimedOut: false);
    }

    private static bool IsBatchFile(string path)
    {
        // Win32 normalizes a name before it looks at the file: trailing dots and spaces are dropped and
        // `name.cmd::$DATA` names that file's default stream. `fake.cmd.` therefore reaches the very
        // batch launcher the refusal exists to stop (CVE-2024-27980), so normalize before the check.
        string name = Path.GetFileName(path);
        const string AlternateDataStream = "::$DATA";
        if (name.EndsWith(AlternateDataStream, StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^AlternateDataStream.Length];
        }

        string extension = Path.GetExtension(name.TrimEnd('.', ' '));
        return string.Equals(extension, ".cmd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".bat", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveExecutable(
        IPlatformEnvironment environment,
        bool requireExecutableBit,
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
                if (File.Exists(candidate) && (!requireExecutableBit || HasExecuteBit(candidate)))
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

    private static async Task<string> ReadCappedAsync(StreamReader reader)
    {
        var builder = new StringBuilder();
        var buffer = new char[8192];

        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            int available = MaximumStdoutBytes - builder.Length;
            if (available > 0)
            {
                builder.Append(buffer, 0, Math.Min(read, available));
            }
        }

        return builder.ToString();
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        var buffer = new char[8192];

        while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0)
        {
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
