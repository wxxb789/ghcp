namespace Ghcp.Features.AccountRegistry;

public sealed class AccountManagementException : Exception
{
    public AccountManagementException(string message, int status, Exception? innerException = null)
        : base(message, innerException)
    {
        Status = status;
    }

    public int Status { get; }
}
