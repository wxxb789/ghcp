using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ghcp.CodecTests.Platform;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Ghcp.MockUpstream.Certificates;

namespace Ghcp.CodecTests;

public sealed class UpstreamTrustAnchorsLoaderTests
{
    [Test]
    [Arguments("twoCertificates", 2)]
    [Arguments("withPrivateKey", 1)]
    [Arguments("exactLimit", 1)]
    [Timeout(10_000)]
    public async Task AcceptsOnlyCertificatesFromBoundedPemBundles(string shape, int expectedCount, CancellationToken ct)
    {
        using var directory = ConfigSandbox.Missing();
        string path = Path.Combine(directory.DirectoryPath, "ca.pem");
        using X509Certificate2 root = TestCertificateAuthority.CreateRoot();
        string pem = root.ExportCertificatePem();
        string text;
        if (shape == "twoCertificates")
        {
            using X509Certificate2 other = TestCertificateAuthority.CreateRoot();
            text = pem + "\n" + other.ExportCertificatePem();
        }
        else if (shape == "withPrivateKey")
        {
            using RSA key = RSA.Create(2048);
            text = key.ExportPkcs8PrivateKeyPem() + "\n" + pem;
        }
        else
        {
            text = pem + "\n" + new string(' ', UpstreamTrustAnchors.MaximumBundleBytes - pem.Length - 1);
        }

        await File.WriteAllTextAsync(path, text, ct);
        using UpstreamTrustAnchors? anchors = await UpstreamTrustAnchors.LoadAsync(path, "GHCP_EXTRA_CA_CERTS", ct);
        await Assert.That(anchors?.Count).IsEqualTo(expectedCount);
    }

    [Test]
    [Arguments("missing", "cannot be read")]
    [Arguments("directory", "cannot be read")]
    [Arguments("relative", "is not an absolute path")]
    [Arguments("keyOnly", "contains no certificate")]
    [Arguments("empty", "contains no certificate")]
    [Arguments("der", "contains no certificate")]
    [Arguments("truncated", "contains an invalid certificate")]
    [Arguments("malformedThenValid", "contains an invalid certificate")]
    [Arguments("invalidDerAfterValid", "contains an invalid certificate")]
    [Arguments("tooLarge", "is larger than 1 MiB")]
    [Timeout(10_000)]
    public async Task RejectsBadBundlesWithOnlyTheSourcePathAndReason(string shape, string reason, CancellationToken ct)
    {
        using var directory = ConfigSandbox.Missing();
        string path = Path.Combine(directory.DirectoryPath, "ca.pem");
        string source = shape == "relative" ? "config.json extraCaCertsPath" : "GHCP_EXTRA_CA_CERTS";
        const string badBlock = "-----BEGIN CERTIFICATE-----\nnot-a-certificate\n";
        const string invalidDer = "-----BEGIN CERTIFICATE-----\nAA==\n-----END CERTIFICATE-----";
        switch (shape)
        {
            case "directory":
                path = directory.DirectoryPath;
                break;
            case "relative":
                path = "some/relative.pem";
                break;
            case "keyOnly":
                using (RSA key = RSA.Create(2048))
                {
                    await File.WriteAllTextAsync(path, key.ExportPkcs8PrivateKeyPem(), ct);
                }

                break;
            case "empty":
                await File.WriteAllTextAsync(path, "", ct);
                break;
            case "der":
            case "malformedThenValid":
            case "invalidDerAfterValid":
                using (X509Certificate2 root = TestCertificateAuthority.CreateRoot())
                {
                    if (shape == "der")
                    {
                        await File.WriteAllBytesAsync(path, root.RawData, ct);
                    }
                    else
                    {
                        string pem = root.ExportCertificatePem();
                        await File.WriteAllTextAsync(
                            path, shape == "malformedThenValid" ? badBlock + pem : pem + "\n" + invalidDer, ct);
                    }
                }

                break;
            case "truncated":
                await File.WriteAllTextAsync(path, badBlock, ct);
                break;
            case "tooLarge":
                await File.WriteAllBytesAsync(path, new byte[UpstreamTrustAnchors.MaximumBundleBytes + 1], ct);
                break;
        }

        var exception = await Assert.ThrowsAsync<UpstreamTrustConfigurationException>(
            async () => (await UpstreamTrustAnchors.LoadAsync(path, source, ct))?.Dispose());
        await Assert.That(exception!.Message).IsEqualTo($"{source} {reason}: {path}");
    }

    [Test]
    [Timeout(10_000)]
    public async Task RejectsSpecialFilesWithoutBlocking(CancellationToken ct)
    {
        using var directory = ConfigSandbox.Missing();
        string path = BundleFifo.CreateSpecialPath(directory.DirectoryPath);
        var failure = await Assert.ThrowsAsync<UpstreamTrustConfigurationException>(() =>
            Task.Run(() => UpstreamTrustAnchors.LoadAsync(path, "GHCP_EXTRA_CA_CERTS", ct), ct).WaitAsync(ct));
        await Assert.That(failure!.Message).IsEqualTo($"GHCP_EXTRA_CA_CERTS cannot be read: {path}");
    }
}
