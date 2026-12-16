using System.Diagnostics;

namespace Ghcp.Platform.Windows;

public sealed class WindowsExternalProcessLauncher : IExternalProcessLauncher
{
    private readonly TimeProvider _timeProvider;

    public WindowsExternalProcessLauncher(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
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

    /// <summary>
    /// Validates a Windows launch target in the policy order: (a) no command-metacharacter or control
    /// character, (b) a fully qualified drive path outside UNC and device namespaces, (c) an existing
    /// regular <c>.exe</c> file with no trailing dot or space and no stream colon after the drive letter.
    /// Refusals never reach <c>Process.Start</c>.
    /// </summary>
    public static ProcessStartInfo BuildRunStartInfo(string fileName, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        // (a) Reject command-line delimiters and control characters before any filesystem lookup.
        // Win32 normalizes names and can drop or reinterpret trailing characters; refusing these
        // characters outright stops quote-splicing and environment/metacharacter spellings.
        foreach (char character in fileName)
        {
            if (character is < ' ' or '\x7f' or '"' or '%' or '^' or '&' or '|' or '<' or '>')
            {
                throw RefusedTarget();
            }
        }

        // (b) Only a drive-qualified absolute path: bare names never search PATH on Windows, and
        // UNC, \\.\, \\?\ and root-relative paths are refused before any file lookup.
        if (!Path.IsPathFullyQualified(fileName)
            || fileName.Length < 3
            || !char.IsAsciiLetter(fileName[0])
            || fileName[1] != ':'
            || (fileName[2] != '\\' && fileName[2] != '/'))
        {
            throw RefusedTarget();
        }

        // (c) File.Exists is false for directories, missing files and alternate data streams.
        // Extension, trailing-dot/space and colon checks keep Win32 from resolving another target.
        if (!File.Exists(fileName)
            || !string.Equals(Path.GetExtension(fileName), ".exe", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith('.')
            || fileName.EndsWith(' ')
            || fileName.AsSpan(2).Contains(':'))
        {
            throw RefusedTarget();
        }

        return ChildProcessRunner.BuildStartInfo(fileName, arguments);
    }

    private static ArgumentException RefusedTarget() =>
        new("refusing to start a target that is not a literal .exe on Windows", "fileName");

    public async Task<ExternalProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan deadline,
        CancellationToken cancellationToken) =>
        await ChildProcessRunner.RunAsync(
            BuildRunStartInfo(fileName, arguments),
            _timeProvider,
            deadline,
            cancellationToken).ConfigureAwait(false);
}
