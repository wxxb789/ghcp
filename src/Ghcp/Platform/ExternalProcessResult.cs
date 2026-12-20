namespace Ghcp.Platform;

/// <summary>
/// One finished child process: captured stdout, its exit code, and whether the deadline killed it. The exit
/// code is <c>-1</c> if the root still has not exited when the launcher returns a timeout result.
/// </summary>
public readonly record struct ExternalProcessResult(string StandardOutput, int ExitCode, bool TimedOut);
