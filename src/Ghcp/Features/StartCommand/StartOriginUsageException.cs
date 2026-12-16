namespace Ghcp.Features.StartCommand;

public sealed class StartOriginUsageException : Exception
{
    public StartOriginUsageException(string message)
        : base(message)
    {
    }
}
