namespace Ghcp.Features.GitHubDeviceFlow;

public sealed class GitHubDeviceFlowException : Exception
{
    public GitHubDeviceFlowException(string message, int? statusCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    public int? StatusCode { get; }

    public bool IsAuthError => StatusCode is 401 or 403;
}
