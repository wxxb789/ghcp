using System.Reflection.PortableExecutable;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Ghcp.MockUpstream.Certificates;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class AuthenticodeTests
{
    [Test, RunOn(OS.Windows), Timeout(30_000)]
    public async Task RealPinnedImagePassesRevocationNoneAndPolicy(CancellationToken ct)
    {
        string path = MsalRuntimeTestSupport.CachedImage();
        using FileStream stream = File.OpenRead(path);
        AuthenticodeVerifier.Outcome outcome = new AuthenticodeVerifier().Verify(
            stream.SafeFileHandle.DangerousGetHandle(), path, AuthenticodeVerifier.RevocationMode.None, load: false);
        await Assert.That(outcome.Passed).IsTrue();
        await Assert.That(outcome.Cause).IsNull();
        using FileStream loadStream = File.OpenRead(path);
        AuthenticodeVerifier.Outcome loadOutcome = new AuthenticodeVerifier().Verify(
            loadStream.SafeFileHandle.DangerousGetHandle(), path, AuthenticodeVerifier.RevocationMode.Online, load: true);
        await Assert.That(loadOutcome.Passed).IsTrue();
        await Assert.That(loadOutcome.Warning).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(30_000)]
    public async Task FlippedTextByteFailsWithBadDigest(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            string destination = Path.Combine(appDirectory, "msalruntime.dll");
            MsalRuntimeTestSupport.FlipTextSectionByte(MsalRuntimeTestSupport.CachedImage(), destination);
            using FileStream stream = File.OpenRead(destination);
            AuthenticodeVerifier.Outcome outcome = new AuthenticodeVerifier().Verify(
                stream.SafeFileHandle.DangerousGetHandle(), destination, AuthenticodeVerifier.RevocationMode.None, load: false);
            await Assert.That(outcome.Passed).IsFalse();
            await Assert.That(outcome.Code).IsEqualTo(unchecked((int)0x80096010));
        }
        finally
        {
            Directory.Delete(appDirectory, recursive: true);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(30_000)]
    public async Task CatalogSignedSystem32ImageWithoutEmbeddedSignatureFails(CancellationToken ct)
    {
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "where.exe");
        using (var pe = new PEReader(File.OpenRead(path)))
        {
            await Assert.That(pe.PEHeaders.PEHeader!.CertificateTableDirectory.Size).IsEqualTo(0);
        }

        using FileStream stream = File.OpenRead(path);
        AuthenticodeVerifier.Outcome outcome = new AuthenticodeVerifier().Verify(
            stream.SafeFileHandle.DangerousGetHandle(), path, AuthenticodeVerifier.RevocationMode.None, load: false);
        await Assert.That((outcome.Passed, outcome.Code)).IsEqualTo((false, (int?)unchecked((int)0x800B0100)));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task SignerPolicyRejectsWrongRootWrongSubjectMissingEkuAndSingleElement(CancellationToken ct)
    {
        using X509Certificate2 root = TestCertificateAuthority.CreateRoot();
        using X509Certificate2 microsoftSubjectLeaf = TestCertificateAuthority.CreateLeaf(
            root, codeSigning: true, subject: AuthenticodeVerifier.LeafSubject);
        await Assert.That(microsoftSubjectLeaf.Subject).IsEqualTo(AuthenticodeVerifier.LeafSubject);
        await Assert.That(AuthenticodeVerifier.CheckPolicy([microsoftSubjectLeaf, root]))
            .Contains("root certificate is not Microsoft Root Certificate Authority 2011");

        using X509Certificate2 namedRoot = TestCertificateAuthority.CreateRoot("CN=Microsoft Root Certificate Authority 2011");
        using X509Certificate2 namedLeaf = TestCertificateAuthority.CreateLeaf(
            namedRoot, codeSigning: true, subject: AuthenticodeVerifier.LeafSubject);
        await Assert.That(AuthenticodeVerifier.CheckPolicy([namedLeaf, namedRoot]))
            .Contains("root certificate is not Microsoft Root Certificate Authority 2011");

        using X509Certificate2 dotnetLeaf = TestCertificateAuthority.CreateLeaf(
            root, codeSigning: true, subject: "CN=.NET, O=Microsoft Corporation, L=Redmond, S=Washington, C=US");
        await Assert.That(AuthenticodeVerifier.CheckPolicy([dotnetLeaf, root]))
            .Contains("leaf subject is not Microsoft Corporation");

        using X509Certificate2 serverAuthLeaf = TestCertificateAuthority.CreateLeaf(
            root, codeSigning: false, subject: AuthenticodeVerifier.LeafSubject);
        await Assert.That(AuthenticodeVerifier.CheckPolicy([serverAuthLeaf, root]))
            .Contains("leaf lacks the Code Signing EKU");

        using X509Certificate2 singleLeaf = TestCertificateAuthority.CreateLeaf(
            root, codeSigning: true, subject: AuthenticodeVerifier.LeafSubject);
        await Assert.That(AuthenticodeVerifier.CheckPolicy([singleLeaf]))
            .Contains("fewer than two certificates");
        await Assert.That(AuthenticodeVerifier.CheckPolicy([microsoftSubjectLeaf, root])).IsNotNull();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ResultMappingCoversOfflineWarningsAndEveryFailureClass(CancellationToken ct)
    {
        AuthenticodeVerifier.Outcome success = AuthenticodeVerifier.MapResult(0, AuthenticodeVerifier.RevocationMode.Online, load: false);
        await Assert.That(success.Passed).IsTrue();
        await Assert.That(success.Warning).IsFalse();
        await Assert.That(success.Cause).IsNull();

        foreach (int offline in new[]
                 {
                     AuthenticodeVerifier.CryptERevocationOffline,
                     AuthenticodeVerifier.CertERevocationFailure,
                 })
        {
            AuthenticodeVerifier.Outcome online = AuthenticodeVerifier.MapResult(
                offline, AuthenticodeVerifier.RevocationMode.Online, load: false);
            await Assert.That(online.Passed).IsTrue();
            await Assert.That(online.Warning).IsTrue();
            await Assert.That(online.Cause).IsEqualTo("revocation could not be checked");
            await Assert.That(online.Code).IsEqualTo(offline);
            await Assert.That(AuthenticodeVerifier.MapResult(
                offline, AuthenticodeVerifier.RevocationMode.Online, load: true).Passed).IsFalse();
            await Assert.That(AuthenticodeVerifier.MapResult(
                offline, AuthenticodeVerifier.RevocationMode.None, load: false).Passed).IsFalse();
        }

        int[] failures =
        [
            unchecked((int)0x800B0100), // TRUST_E_NOSIGNATURE
            unchecked((int)0x80096010), // TRUST_E_BAD_DIGEST
            unchecked((int)0x800B0109), // CERT_E_UNTRUSTEDROOT
            unchecked((int)0x800B010A), // CERT_E_CHAINING
            unchecked((int)0x800B0111), // TRUST_E_EXPLICIT_DISTRUST
            unchecked((int)0x80004005),
        ];
        foreach (int failure in failures)
        {
            AuthenticodeVerifier.Outcome outcome = AuthenticodeVerifier.MapResult(
                failure, AuthenticodeVerifier.RevocationMode.Online, load: false);
            await Assert.That(outcome.Passed).IsFalse();
            await Assert.That(outcome.Warning).IsFalse();
            await Assert.That(outcome.Code).IsEqualTo(failure);
            await Assert.That(outcome.Cause).Contains($"0x{failure:X8}");
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task OfflineRevocationWarningStillRequiresTheSignerPolicy(CancellationToken ct)
    {
        AuthenticodeVerifier.Outcome offline = AuthenticodeVerifier.MapResult(
            AuthenticodeVerifier.CryptERevocationOffline, AuthenticodeVerifier.RevocationMode.Online, load: false);
        await Assert.That((offline.Passed, offline.Warning)).IsEqualTo((true, true));

        var wrongSigner = new AuthenticodeVerifier.Outcome(
            false, false, "leaf subject is not Microsoft Corporation");
        AuthenticodeVerifier.Outcome refused = AuthenticodeVerifier.Conclude(offline, wrongSigner);
        await Assert.That((refused.Passed, refused.Warning, refused.Cause, refused.Code))
            .IsEqualTo((false, false, "leaf subject is not Microsoft Corporation", (int?)null));

        var rightSigner = new AuthenticodeVerifier.Outcome(true, false, null);
        AuthenticodeVerifier.Outcome accepted = AuthenticodeVerifier.Conclude(offline, rightSigner);
        await Assert.That((accepted.Passed, accepted.Warning, accepted.Cause, accepted.Code))
            .IsEqualTo((true, true, "revocation could not be checked",
                (int?)AuthenticodeVerifier.CryptERevocationOffline));

        foreach (int failure in new[] { unchecked((int)0x80096010), unchecked((int)0x800B0109) })
        {
            AuthenticodeVerifier.Outcome hard = AuthenticodeVerifier.MapResult(
                failure, AuthenticodeVerifier.RevocationMode.Online, load: false);
            await Assert.That(AuthenticodeVerifier.Conclude(hard, rightSigner)).IsEqualTo(hard);
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task TrustFlagsUseNoRevocationAtLoadAndWholeChainAtOnlineInstall(CancellationToken ct)
    {
        (int noneChecks, uint cacheFlags) = AuthenticodeVerifier.FlagsFor(
            AuthenticodeVerifier.RevocationMode.None, load: false);
        await Assert.That(noneChecks).IsEqualTo(AuthenticodeVerifier.WtdRevokeNone);
        await Assert.That((cacheFlags & AuthenticodeVerifier.WtdCacheOnlyUrlRetrieval) != 0).IsTrue();

        (int onlineChecks, uint onlineFlags) = AuthenticodeVerifier.FlagsFor(
            AuthenticodeVerifier.RevocationMode.Online, load: false);
        await Assert.That(onlineChecks).IsEqualTo(AuthenticodeVerifier.WtdRevokeWholeChain);
        await Assert.That(onlineFlags).IsEqualTo(0u);

        foreach (AuthenticodeVerifier.RevocationMode mode in
                 new[] { AuthenticodeVerifier.RevocationMode.None, AuthenticodeVerifier.RevocationMode.Online })
        {
            (int loadChecks, uint loadFlags) = AuthenticodeVerifier.FlagsFor(mode, load: true);
            await Assert.That(loadChecks).IsEqualTo(AuthenticodeVerifier.WtdRevokeNone);
            await Assert.That((loadFlags & AuthenticodeVerifier.WtdCacheOnlyUrlRetrieval) != 0).IsTrue();
        }
    }
}
