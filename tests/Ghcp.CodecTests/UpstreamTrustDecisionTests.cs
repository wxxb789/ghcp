using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Ghcp.MockUpstream.Certificates;

namespace Ghcp.CodecTests;

public sealed class UpstreamTrustDecisionTests
{
    [Test]
    [Timeout(10_000)]
    public async Task PlatformSuccessNeedsNoExtraTrust(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Assert.That(UpstreamTrustAnchors.Validate(null, null, SslPolicyErrors.None, null)).IsTrue();
    }

    [Test]
    [Arguments("A", "A", false, SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [Arguments("B", "A", false, SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [Arguments("A", "A", false, SslPolicyErrors.RemoteCertificateNameMismatch, false)]
    [Arguments("A", "A", false, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [Arguments("A", "A", false, SslPolicyErrors.RemoteCertificateNotAvailable, false)]
    [Arguments("expired", "A", false, SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [Arguments("clientAuth", "A", false, SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [Arguments("noCDP", "A", false, SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [Arguments("I", "I", true, SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [Arguments("I", "A", true, SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [Arguments("I", "AI", true, SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [Arguments("I", "AI", false, SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [Arguments("I", "A", false, SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [Arguments("self", "self", false, SslPolicyErrors.RemoteCertificateChainErrors, true)]
    [Arguments("A", "", false, SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [Timeout(10_000)]
    public async Task RebuildPreservesPlatformPolicyAndRequiresATrustedChain(
        string leafKind, string bundle, bool peerIntermediate, SslPolicyErrors errors, bool expected,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using X509Certificate2 root = TestCertificateAuthority.CreateRoot();
        using X509Certificate2? other = leafKind == "B" ? TestCertificateAuthority.CreateRoot() : null;
        using X509Certificate2? intermediate =
            leafKind == "I" ? TestCertificateAuthority.CreateIntermediate(root) : null;
        X509Certificate2? issuer = leafKind == "self" ? null : intermediate ?? other ?? root;
        using X509Certificate2 leaf = TestCertificateAuthority.CreateLeaf(
            issuer, expired: leafKind == "expired", clientAuth: leafKind == "clientAuth");
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(TestCertificateAuthority.ServerAuth));
        if (peerIntermediate)
        {
            chain.ChainPolicy.ExtraStore.Add(intermediate!);
        }

        var certificates = new X509Certificate2Collection();
        foreach (X509Certificate2 certificate in bundle switch
        {
            "A" => new[] { root },
            "I" => [intermediate!],
            "AI" => [root, intermediate!],
            "self" => [leaf],
            _ => Array.Empty<X509Certificate2>(),
        })
        {
            certificates.Add(X509CertificateLoader.LoadCertificate(certificate.RawData));
        }

        using UpstreamTrustAnchors? anchors = certificates.Count == 0 ? null : new(certificates);
        await Assert.That(UpstreamTrustAnchors.Validate(leaf, chain, errors, anchors)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    [Timeout(10_000)]
    public async Task RebuildDisposesTheChainAndItsCertificatesOnBothOutcomes(bool trusted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using X509Certificate2 root = TestCertificateAuthority.CreateRoot();
        using X509Certificate2 other = TestCertificateAuthority.CreateRoot();
        using X509Certificate2 leaf = TestCertificateAuthority.CreateLeaf(trusted ? root : other);
        using var original = new X509Chain();
        original.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        original.ChainPolicy.DisableCertificateDownloads = true;
        using var anchors = new UpstreamTrustAnchors(new X509Certificate2Collection(
            X509CertificateLoader.LoadCertificate(root.RawData)));
        var observation = new ObservedChain();
        try
        {
            await Assert.That(UpstreamTrustAnchors.Validate(
                leaf, original, SslPolicyErrors.RemoteCertificateChainErrors, anchors, () => observation)).IsEqualTo(trusted);
            await Assert.That(observation.Disposals).IsEqualTo(1);
            await Assert.That(observation.ElementCount > 0).IsTrue();
            await Assert.That(observation.UndisposedCertificates).IsEqualTo(0);
        }
        finally
        {
            if (observation.Disposals == 0)
            {
                observation.Dispose();
            }
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    [Timeout(10_000)]
    public async Task RebuildClonesThePlatformPolicyAndChangesOnlyTrustMode(bool trusted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using X509Certificate2 root = TestCertificateAuthority.CreateRoot();
        using X509Certificate2 other = TestCertificateAuthority.CreateRoot();
        using X509Certificate2 intermediate = TestCertificateAuthority.CreateIntermediate(root);
        using X509Certificate2 leaf = TestCertificateAuthority.CreateLeaf(trusted ? root : other);
        using var original = new X509Chain();
        original.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        original.ChainPolicy.RevocationFlag = X509RevocationFlag.EntireChain;
        original.ChainPolicy.DisableCertificateDownloads = true;
        original.ChainPolicy.ApplicationPolicy.Add(new Oid(TestCertificateAuthority.ServerAuth));
        original.ChainPolicy.ExtraStore.Add(intermediate);
        using var anchors = new UpstreamTrustAnchors(new X509Certificate2Collection(
            X509CertificateLoader.LoadCertificate(root.RawData)));
        var observation = new ObservedChain();
        try
        {
            await Assert.That(UpstreamTrustAnchors.Validate(
                leaf, original, SslPolicyErrors.RemoteCertificateChainErrors, anchors, () => observation))
                .IsEqualTo(trusted);
            await Assert.That(observation.Disposals).IsEqualTo(1);
            await Assert.That(observation.PolicyRevocationMode).IsEqualTo(X509RevocationMode.NoCheck);
            await Assert.That(observation.PolicyRevocationFlag).IsEqualTo(X509RevocationFlag.EntireChain);
            await Assert.That(observation.PolicyDisableCertificateDownloads).IsTrue();
            await Assert.That(observation.PolicyApplicationOids.SequenceEqual(
                new[] { TestCertificateAuthority.ServerAuth })).IsTrue();
            await Assert.That(observation.PolicyVerificationFlags).IsEqualTo(X509VerificationFlags.NoFlag);
            await Assert.That(observation.PolicyTrustMode).IsEqualTo(X509ChainTrustMode.CustomRootTrust);
            await Assert.That(observation.PolicyCustomTrustCount).IsEqualTo(1);
            await Assert.That(observation.PolicyExtraStoreCount).IsEqualTo(1);
        }
        finally
        {
            if (observation.Disposals == 0)
            {
                observation.Dispose();
            }
        }
    }

    private sealed class ObservedChain : X509Chain
    {
        public int Disposals { get; private set; }
        public int ElementCount { get; private set; }
        public int UndisposedCertificates { get; private set; }
        public X509RevocationMode PolicyRevocationMode { get; private set; }
        public X509RevocationFlag PolicyRevocationFlag { get; private set; }
        public bool PolicyDisableCertificateDownloads { get; private set; }
        public string?[] PolicyApplicationOids { get; private set; } = [];
        public X509VerificationFlags PolicyVerificationFlags { get; private set; }
        public X509ChainTrustMode PolicyTrustMode { get; private set; }
        public int PolicyCustomTrustCount { get; private set; }
        public int PolicyExtraStoreCount { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Disposals++;
                ElementCount = ChainElements.Count;
                PolicyRevocationMode = ChainPolicy.RevocationMode;
                PolicyRevocationFlag = ChainPolicy.RevocationFlag;
                PolicyDisableCertificateDownloads = ChainPolicy.DisableCertificateDownloads;
                PolicyApplicationOids = [.. ChainPolicy.ApplicationPolicy.Cast<Oid>().Select(oid => oid.Value)];
                PolicyVerificationFlags = ChainPolicy.VerificationFlags;
                PolicyTrustMode = ChainPolicy.TrustMode;
                PolicyCustomTrustCount = ChainPolicy.CustomTrustStore.Count;
                PolicyExtraStoreCount = ChainPolicy.ExtraStore.Count;
                foreach (X509ChainElement element in ChainElements)
                {
                    if (element.Certificate.Handle != IntPtr.Zero)
                    {
                        UndisposedCertificates++;
                        element.Certificate.Dispose();
                    }
                }
            }

            base.Dispose(disposing);
        }
    }
}
