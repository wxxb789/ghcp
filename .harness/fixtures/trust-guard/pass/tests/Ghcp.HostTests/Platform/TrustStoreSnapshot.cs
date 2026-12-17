using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    private readonly List<string> _testCertificates = [];

    public static void Capture()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        HashSet<string> thumbprints = [];
        thumbprints.Add("b");
        var result = new TrustStoreSnapshot();
        result._testCertificates.Add("b");
        const string escapedText = "\u0053";
        const char tab = '\u0009';
    }
}
