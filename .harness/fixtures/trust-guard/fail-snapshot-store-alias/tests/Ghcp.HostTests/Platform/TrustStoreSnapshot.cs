using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static void Add(StoreName name, StoreLocation location, X509Certificate2 certificate)
    {
        using var store = new X509Store(name, location);
        var thumbprints = store;
        thumbprints.Add(certificate);
    }
}
