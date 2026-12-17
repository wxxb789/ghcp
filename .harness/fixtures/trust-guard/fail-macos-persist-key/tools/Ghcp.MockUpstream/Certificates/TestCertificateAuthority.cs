using System.Security.Cryptography.X509Certificates;

namespace Ghcp.MockUpstream.Certificates;

public static class TestCertificateAuthority
{
    public static X509Certificate2 Load(byte[] pfx, string password) =>
        X509CertificateLoader.LoadPkcs12(pfx, password, X509KeyStorageFlags.PersistKeySet);
}
