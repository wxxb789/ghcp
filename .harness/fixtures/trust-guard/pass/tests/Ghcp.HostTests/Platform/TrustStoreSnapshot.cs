using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static void Capture()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var values = new[] { "a" };
        var copy = new List<string>(values);
        copy.Add("b");
    }
}
