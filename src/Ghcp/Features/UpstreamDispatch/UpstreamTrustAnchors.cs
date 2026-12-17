using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ghcp.Platform;

namespace Ghcp.Features.UpstreamDispatch;

public sealed class UpstreamTrustAnchors : IDisposable
{
    internal const int MaximumBundleBytes = 1024 * 1024;
    private const string CertificateBegin = "-----BEGIN CERTIFICATE-----";
    private readonly X509Certificate2Collection _certificates;

    internal UpstreamTrustAnchors(X509Certificate2Collection certificates) => _certificates = certificates;

    internal int Count => _certificates.Count;

    public static async Task<UpstreamTrustAnchors?> LoadAsync(
        string? path, string source, CancellationToken cancellationToken)
    {
        if (path is null)
        {
            return null;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            throw Invalid(path, source, "is not an absolute path");
        }

        byte[] buffer;
        int count;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using FileStream stream = RegularFileReader.Open(path);
            long length = stream.Length;
            if (length > MaximumBundleBytes)
            {
                throw Invalid(path, source, "is larger than 1 MiB");
            }

            // Read one byte past the cap so a file that grows during the read is still bounded.
            buffer = new byte[MaximumBundleBytes + 1];
            count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw Invalid(path, source, "cannot be read");
        }

        if (count > MaximumBundleBytes)
        {
            throw Invalid(path, source, "is larger than 1 MiB");
        }

        return Parse(Encoding.UTF8.GetString(buffer, 0, count), path, source);
    }

    private static UpstreamTrustAnchors Parse(string text, string path, string source)
    {
        var certificates = new X509Certificate2Collection();
        ReadOnlySpan<char> remaining = text;
        try
        {
            while (remaining.IndexOf(CertificateBegin, StringComparison.Ordinal) is int start && start >= 0)
            {
                remaining = remaining[start..];
                // PemEncoding may skip a malformed block and find a later well-formed one.
                if (!PemEncoding.TryFind(remaining, out PemFields fields) || fields.Location.Start.Value != 0)
                {
                    throw Invalid(path, source, "contains an invalid certificate");
                }

                certificates.Add(X509Certificate2.CreateFromPem(remaining[fields.Location]));
                remaining = remaining[fields.Location.End.Value..];
            }

            return certificates.Count > 0
                ? new UpstreamTrustAnchors(certificates)
                : throw Invalid(path, source, "contains no certificate");
        }
        catch (CryptographicException)
        {
            DisposeCertificates(certificates);
            throw Invalid(path, source, "contains an invalid certificate");
        }
        catch
        {
            DisposeCertificates(certificates);
            throw;
        }
    }

    public void Apply(SocketsHttpHandler handler) =>
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            Validate(certificate, chain, errors, this);

    internal static bool Validate(
        X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors, UpstreamTrustAnchors? anchors,
        Func<X509Chain>? chainFactory = null)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (errors != SslPolicyErrors.RemoteCertificateChainErrors
            || certificate is not X509Certificate2 leaf || chain is null || anchors is null)
        {
            return false;
        }

        using X509Chain rebuilt = chainFactory?.Invoke() ?? new X509Chain();
        rebuilt.ChainPolicy = chain.ChainPolicy.Clone();
        rebuilt.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        rebuilt.ChainPolicy.CustomTrustStore.Clear();
        rebuilt.ChainPolicy.CustomTrustStore.AddRange(anchors._certificates);
        try
        {
            return rebuilt.Build(leaf);
        }
        finally
        {
            foreach (X509ChainElement element in rebuilt.ChainElements)
            {
                element.Certificate.Dispose();
            }
        }
    }

    public void Dispose() => DisposeCertificates(_certificates);

    private static void DisposeCertificates(X509Certificate2Collection certificates)
    {
        foreach (X509Certificate2 certificate in certificates)
        {
            certificate.Dispose();
        }
    }

    private static UpstreamTrustConfigurationException Invalid(string path, string source, string reason) =>
        new($"{source} {reason}: {path}");
}
