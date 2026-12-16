using System.Diagnostics;
using System.Text;

namespace Ghcp.Platform;

/// <summary>
/// The one child-process runner behind <see cref="IExternalProcessLauncher.RunAsync"/>: no shell, no window,
/// stdin closed, stdout capped, and the tree killed at the deadline. ghc-proxy's <c>execFile</c> equivalent:
/// Node never starts a batch file without a shell (EINVAL, CVE-2024-27980), so Windows starts only a
/// target whose name literally ends in <c>.exe</c> and refuses everything else.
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

        if (rules.RequireExeSuffix && !HasExecutableSuffix(fileName))
        {
            throw new ArgumentException(
                "refusing to start a target that is not a literal .exe on Windows",
                nameof(fileName));
        }

        string executable = ResolveExecutable(environment, rules.RequireExecutableBit, fileName);

        if (rules.RequireExeSuffix && !HasExecutableSuffix(executable))
        {
            throw new ArgumentException(
                "refusing to start a target that is not a literal .exe on Windows",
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

    // Allowlist, not a batch denylist: the run may only start a PE image the caller named with the
    // literal `.exe` suffix and nothing after it. Win32 drops trailing dots, spaces, tabs, newlines,
    // quotes and U+00A0 before it opens a name, and reads `name::$DATA` as that same file, so a
    // `fake.cmd.` or `fake.cmd\t` spelling reaches the very batch launcher this check exists to stop
    // (CVE-2024-27980). Requiring the unmodified suffix refuses every one of those spellings along with
    // `.cmd`, `.bat`, `.com`, extensionless, alternate-data-stream and directory names.
    private static bool HasExecutableSuffix(string path) =>
        Path.GetFileName(path).EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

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
