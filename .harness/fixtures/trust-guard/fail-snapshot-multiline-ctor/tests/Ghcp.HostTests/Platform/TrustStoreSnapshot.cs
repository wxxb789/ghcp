using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static void Open()
    {
        using var store = new X509Store(
            StoreName.Root,
            StoreLocation.CurrentUser,
            OpenFlags.ReadOnly);
    }
}
