namespace Ghcp.Platform;

public sealed class CredentialProtectionException : Exception
{
    public CredentialProtectionException(string message)
        : base(message)
    {
    }

    public CredentialProtectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
