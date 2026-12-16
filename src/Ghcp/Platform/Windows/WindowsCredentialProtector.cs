using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsCredentialProtector : ICredentialProtector
{
    public const string DpapiPrefix = "dpapi:v1:";

    public string Protect(string canonicalBase64, string accountName)
    {
        ArgumentException.ThrowIfNullOrEmpty(canonicalBase64);
        byte[] ascii = Encoding.ASCII.GetBytes(canonicalBase64);
        byte[] protectedBytes = ProtectedData.Protect(ascii, optionalEntropy: null, DataProtectionScope.CurrentUser);
        return DpapiPrefix + Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string storedValue, string accountName, string credentialsPath)
    {
        ArgumentNullException.ThrowIfNull(storedValue);

        if (!storedValue.StartsWith(DpapiPrefix, StringComparison.Ordinal))
        {
            return storedValue;
        }

        string payload = storedValue[DpapiPrefix.Length..];
        if (payload.Length == 0)
        {
            throw new CredentialProtectionException(
                $"credentials.json at {credentialsPath} contains an invalid DPAPI envelope for account \"{accountName}\". The file was left unchanged.");
        }

        try
        {
            byte[] protectedBytes = Convert.FromBase64String(payload);
            byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
            return Encoding.ASCII.GetString(plainBytes);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new CredentialProtectionException(
                $"credentials.json at {credentialsPath} contains a corrupted or undecryptable DPAPI envelope for account \"{accountName}\". The file was left unchanged.",
                ex);
        }
    }
}
