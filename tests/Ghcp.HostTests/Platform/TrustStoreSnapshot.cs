using System.Security.Cryptography.X509Certificates;
using Ghcp.MockUpstream;
using Ghcp.MockUpstream.Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    private readonly Dictionary<string, HashSet<string>> _stores = new(StringComparer.Ordinal);
    private readonly List<string> _testCertificates = [];

    public static void VerifyWindows(TrustStoreSnapshot? snapshot)
    {
        // TUnit can run teardown on other OSes even when every test was skipped.
        if (OperatingSystem.IsWindows())
        {
            snapshot!.Verify();
        }
    }

    public static TrustStoreSnapshot Capture()
    {
        var result = new TrustStoreSnapshot();
        if (!OperatingSystem.IsWindows())
        {
            return result;
        }

        foreach (StoreLocation location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            foreach (StoreName name in new[] { StoreName.CertificateAuthority, StoreName.Root })
            {
                string storeId = $"{location}/{name}";
                using var store = new X509Store(name, location);
                store.Open(OpenFlags.ReadOnly);
                HashSet<string> thumbprints = [];
                foreach (X509Certificate2 certificate in store.Certificates)
                {
                    using (certificate)
                    {
                        thumbprints = [.. thumbprints, certificate.Thumbprint];
                        if (certificate.Subject.StartsWith(TestCertificateAuthority.SubjectPrefix, StringComparison.Ordinal)
                            || certificate.Issuer.StartsWith(TestCertificateAuthority.SubjectPrefix, StringComparison.Ordinal))
                        {
                            result._testCertificates.Insert(
                                result._testCertificates.Count, storeId + "/" + certificate.Thumbprint);
                        }
                    }
                }

                result._stores[storeId] = thumbprints;
            }
        }

        return result;
    }

    public void Verify()
    {
        TrustStoreSnapshot after = Capture();
        if (_stores.Count == 0)
        {
            Console.WriteLine("Trust store snapshot: Windows-only BCL write path; no stores opened.");
        }

        foreach ((string id, HashSet<string> before) in _stores)
        {
            HashSet<string> current = after._stores[id];
            Console.WriteLine($"Trust store {id}: {before.Count} -> {current.Count}; changed: {!before.SetEquals(current)}");
        }

        if (_testCertificates.Concat(after._testCertificates).Distinct().ToArray() is { Length: > 0 } unexpected)
        {
            throw new InvalidOperationException("Test certificates present in trust stores: " + string.Join(", ", unexpected));
        }
    }
}
