namespace Ghcp.Platform;

public interface ICredentialProtector
{
    string Protect(string canonicalBase64, string accountName);

    string Unprotect(string storedValue, string accountName, string credentialsPath);
}
