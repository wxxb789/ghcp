namespace Ghcp.Platform;

/// <summary>One finished child process: captured stdout, its exit code, and whether the deadline killed it.</summary>
public readonly record struct ExternalProcessResult(string StandardOutput, int ExitCode, bool TimedOut);
