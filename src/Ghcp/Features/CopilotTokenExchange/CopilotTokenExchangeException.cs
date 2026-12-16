namespace Ghcp.Features.CopilotTokenExchange;

public sealed class CopilotTokenExchangeException : Exception
{
    public CopilotTokenExchangeException(string message)
        : base(message)
    {
    }
}
