namespace Ghcp.Platform;

public sealed record ProcessLivenessResult(ProcessLivenessState State, Exception? Cause = null)
{
    public static ProcessLivenessResult Running { get; } = new(ProcessLivenessState.Running);

    public static ProcessLivenessResult Exited { get; } = new(ProcessLivenessState.Exited);

    public static ProcessLivenessResult Unavailable(Exception cause) =>
        new(ProcessLivenessState.Unavailable, cause);
}
