namespace Ghcp.Platform;

/// <summary>
/// One finished child process: captured stdout, its exit code, and whether the deadline killed it. The exit
/// code is <c>-1</c> when the root had not exited by the end of <see cref="ChildProcessRunner.KillGrace"/>.
/// </summary>
public readonly record struct ExternalProcessResult(string StandardOutput, int ExitCode, bool TimedOut);
