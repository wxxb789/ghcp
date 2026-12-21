using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

internal static class TrustStoreSnapshot
{
    internal static void Capture(StoreName name, StoreLocation location)
    {
        using (var other = new X509Store(name, location))
        {
        }

        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadOnly);
        if (store is null)
        {
            return;
        }
        foreach (X509Certificate2 certificate in store.Certificates)
        {
            certificate.Dispose();
        }
    }

    internal static X509KeyStorageFlags KeyStorage => X509KeyStorageFlags.MachineKeySet;
}
