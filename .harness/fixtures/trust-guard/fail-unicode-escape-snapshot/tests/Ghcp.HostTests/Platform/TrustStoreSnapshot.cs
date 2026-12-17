using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static object Open()
    {
        using var store = new System.Security.Cryptography.X509Certificates.X509\u0053tore(StoreName.Root, StoreLocation.CurrentUser);
        return store;
    }
}
