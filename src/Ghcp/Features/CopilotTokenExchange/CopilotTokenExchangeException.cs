namespace Ghcp.Features.CopilotTokenExchange;

public sealed class CopilotTokenExchangeException : Exception
{
    public CopilotTokenExchangeException(
        string message,
        int? statusCode = null,
        bool isTransient = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        IsTransient = isTransient;
    }

    public int? StatusCode { get; }

    public bool IsTransient { get; }
}
