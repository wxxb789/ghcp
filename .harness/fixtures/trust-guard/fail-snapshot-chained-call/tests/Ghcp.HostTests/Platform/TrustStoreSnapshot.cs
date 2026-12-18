using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static void Mutate(X509Certificate2 certificate)
    {
        new X509Store(StoreName.Root, StoreLocation.CurrentUser).Add(certificate);
    }
}
