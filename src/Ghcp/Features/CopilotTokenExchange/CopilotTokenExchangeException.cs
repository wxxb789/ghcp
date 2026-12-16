namespace Ghcp.Features.CopilotTokenExchange;

public sealed class CopilotTokenExchangeException : Exception
{
    public CopilotTokenExchangeException(
        string message,
        bool isTransient = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        IsTransient = isTransient;
    }

    public bool IsTransient { get; }
}
