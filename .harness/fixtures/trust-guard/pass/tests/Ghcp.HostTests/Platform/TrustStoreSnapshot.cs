using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    private readonly List<string> _testCertificates = [];

    public void Capture(StoreName name, StoreLocation location)
    {
        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadOnly);
        foreach (X509Certificate2 certificate in store.Certificates)
        {
            _testCertificates.Add(certificate.Thumbprint);
        }

        var result = new TrustStoreSnapshot();
        result._testCertificates.Add("b");
        const string escapedText = "\u0053";
        const char tab = '\u0009';
        _testCertificates.Add(escapedText + tab);
    }
}
