namespace Ghcp.Platform.Unix;

public sealed class UnixCredentialProtector : ICredentialProtector
{
    public const string DpapiPrefix = "dpapi:v1:";

    public string Protect(string canonicalBase64, string accountName)
    {
        ArgumentException.ThrowIfNullOrEmpty(canonicalBase64);
        return canonicalBase64;
    }

    public string Unprotect(string storedValue, string accountName, string credentialsPath)
    {
        ArgumentNullException.ThrowIfNull(storedValue);

        if (storedValue.StartsWith(DpapiPrefix, StringComparison.Ordinal))
        {
            throw new CredentialProtectionException(
                $"credentials.json at {credentialsPath} contains a Windows DPAPI-protected token for account \"{accountName}\", which cannot be read on this OS. The file was left unchanged.");
        }

        return storedValue;
    }
}
