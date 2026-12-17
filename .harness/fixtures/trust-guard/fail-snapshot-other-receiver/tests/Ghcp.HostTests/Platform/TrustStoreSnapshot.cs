using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static void Record(StoreName name, StoreLocation location, X509Certificate2 certificate)
    {
        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadOnly);
        var s = store;
        s.Add(certificate);
    }
}
