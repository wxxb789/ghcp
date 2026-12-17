using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static void Record(X509Certificate2 certificate)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        store.Add(certificate);
    }
}
