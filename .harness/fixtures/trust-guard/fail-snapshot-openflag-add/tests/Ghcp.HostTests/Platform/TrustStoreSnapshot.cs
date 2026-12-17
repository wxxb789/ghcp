using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static void Open(StoreName name, StoreLocation location)
    {
        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadOnly + 1);
    }
}
