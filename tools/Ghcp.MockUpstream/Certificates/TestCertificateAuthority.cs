using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Ghcp.MockUpstream.Certificates;

internal static class TestCertificateAuthority
{
    public const string SubjectPrefix = "CN=ghcp-0004c-test-";
    public const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    private const string ClientAuth = "1.3.6.1.5.5.7.3.2";
    public const string CodeSigning = "1.3.6.1.5.5.7.3.3";

    public static X509Certificate2 CreateRoot(string? subject = null) => Create(null, ca: true, subject: subject);

    public static X509Certificate2 CreateIntermediate(X509Certificate2 issuer) => Create(issuer, ca: true);

    public static X509Certificate2 CreateLeaf(
        X509Certificate2? issuer, bool wrongName = false, bool expired = false, bool clientAuth = false,
        bool codeSigning = false, string? subject = null) =>
        Create(issuer, ca: false, wrongName, expired, clientAuth, codeSigning, subject);

    /// <summary>Leaf certificate for one CONNECT TLS front SNI host, issued by the harness CA.</summary>
    public static X509Certificate2 CreateLeafForHost(X509Certificate2 issuer, string host) =>
        Create(issuer, ca: false, dnsName: host);

    public static X509Certificate2 LoadTlsLeaf(X509Certificate2 leaf)
    {
        string password = Guid.NewGuid().ToString("N");
        byte[] pfx = leaf.Export(X509ContentType.Pkcs12, password);
        try
        {
            return X509CertificateLoader.LoadPkcs12(pfx, password);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    public static X509Certificate2 CreateTlsBundle(string directory, bool wrongName = false)
    {
        using X509Certificate2 rootA = CreateRoot();
        using X509Certificate2 rootB = CreateRoot();
        using X509Certificate2 leaf = CreateLeaf(rootA, wrongName);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "ca-a.pem"), rootA.ExportCertificatePem());
        File.WriteAllText(Path.Combine(directory, "ca-b.pem"), rootB.ExportCertificatePem());
        return LoadTlsLeaf(leaf);
    }

    private static X509Certificate2 Create(
        X509Certificate2? issuer, bool ca, bool wrongName = false, bool expired = false, bool clientAuth = false,
        bool codeSigning = false, string? subject = null, string? dnsName = null)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(
            subject ?? SubjectPrefix + Guid.NewGuid().ToString("N"), key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            ca ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign
               : X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        if (!ca)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName(dnsName ?? (wrongName ? "other.test" : "localhost"));
            if (!wrongName && dnsName is null)
            {
                san.AddIpAddress(IPAddress.Loopback);
            }

            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new(codeSigning ? CodeSigning : clientAuth ? ClientAuth : ServerAuth) }, true));
        }

        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        DateTimeOffset from = ca ? now.AddDays(-30) : now.AddDays(-2);
        DateTimeOffset to = expired ? now.AddDays(-1) : now.AddDays(ca ? 365 : 30);
        if (issuer is null)
        {
            return request.CreateSelfSigned(from, to);
        }

        if (ca)
        {
            from = new DateTimeOffset(issuer.NotBefore.ToUniversalTime()).AddSeconds(1);
            to = new DateTimeOffset(issuer.NotAfter.ToUniversalTime()).AddSeconds(-1);
        }

        using X509Certificate2 certificate = request.Create(issuer, from, to, RandomNumberGenerator.GetBytes(16));
        return certificate.CopyWithPrivateKey(key);
    }
}
