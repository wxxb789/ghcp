using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class AuthenticodeVerifier
{
    internal const string LeafSubject =
        "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    internal const string CodeSigningOid = "1.3.6.1.5.5.7.3.3";

    internal const string RootThumbprint = "8F43288AD272F3103B6FB1428485EA3014C0BCFE";

    internal const int WtdRevokeNone = 0;

    internal const int WtdRevokeWholeChain = 1;

    internal const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    internal const int CryptERevocationOffline = unchecked((int)0x80092013);

    internal const int CertERevocationFailure = unchecked((int)0x800B010E);

    private const uint WtdUiNone = 2;

    private const uint WtdChoiceFile = 1;

    private const uint WtdStateActionVerify = 1;

    private const uint WtdStateActionClose = 2;

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    internal enum RevocationMode
    {
        None,
        Online,
    }

    internal sealed record Outcome(bool Passed, bool Warning, string? Cause, int? Code = null);

    internal static (int RevocationChecks, uint ProviderFlags) FlagsFor(RevocationMode mode, bool load)
    {
        if (load || mode == RevocationMode.None)
        {
            return (WtdRevokeNone, WtdCacheOnlyUrlRetrieval);
        }

        return (WtdRevokeWholeChain, 0);
    }

    internal static Outcome MapResult(int hr, RevocationMode mode, bool load)
    {
        if (hr == 0)
        {
            return new Outcome(true, false, null);
        }

        if (!load && mode == RevocationMode.Online
            && hr is CryptERevocationOffline or CertERevocationFailure)
        {
            return new Outcome(true, true, "revocation could not be checked", hr);
        }

        return new Outcome(false, false, $"signature verification failed (0x{hr:X8})", hr);
    }

    internal static string? CheckPolicy(IReadOnlyList<X509Certificate2> chain)
    {
        if (chain.Count < 2)
        {
            return "signature chain has fewer than two certificates";
        }

        X509Certificate2 leaf = chain[0];
        if (!string.Equals(leaf.Subject, LeafSubject, StringComparison.Ordinal))
        {
            return "leaf subject is not Microsoft Corporation";
        }

        bool codeSigning = leaf.Extensions
            .OfType<X509EnhancedKeyUsageExtension>()
            .Any(extension => extension.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == CodeSigningOid));
        if (!codeSigning)
        {
            return "leaf lacks the Code Signing EKU";
        }

        X509Certificate2 root = chain[^1];
        if (!string.Equals(root.Thumbprint, RootThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return "root certificate is not Microsoft Root Certificate Authority 2011";
        }

        return null;
    }

    internal Outcome Verify(nint fileHandle, string path, RevocationMode mode, bool load)
    {
        unsafe
        {
            fixed (char* pathPointer = path)
            {
                var fileInfo = new WinTrustFileInfo
                {
                    Size = (uint)sizeof(WinTrustFileInfo),
                    FilePath = (nint)pathPointer,
                    FileHandle = fileHandle,
                    KnownSubject = 0,
                };

                (int revocationChecks, uint providerFlags) = FlagsFor(mode, load);
                var data = new WinTrustData
                {
                    Size = (uint)sizeof(WinTrustData),
                    PolicyCallbackData = 0,
                    SipClientData = 0,
                    UiChoice = WtdUiNone,
                    RevocationChecks = (uint)revocationChecks,
                    UnionChoice = WtdChoiceFile,
                    File = (nint)(&fileInfo),
                    StateAction = WtdStateActionVerify,
                    StateData = 0,
                    UrlReference = 0,
                    ProviderFlags = providerFlags,
                    UiContext = 0,
                    SignatureSettings = 0,
                };

                Guid action = GenericVerifyV2;
                int hr = NativeWinVerifyTrust(new nint(-1), &action, (nint)(&data));
                Outcome? policyFailure = null;
                if (hr == 0)
                {
                    policyFailure = ReadChainAndCheck(data.StateData);
                }

                if (data.StateData != 0)
                {
                    uint closeData = WtdStateActionClose;
                    ReadOnlySpan<byte> current = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1));
                    fixed (byte* dataPointer = current)
                    {
                        var close = *(WinTrustData*)dataPointer;
                        close.StateAction = closeData;
                        _ = NativeWinVerifyTrust(new nint(-1), &action, (nint)(&close));
                    }
                }

                if (hr != 0)
                {
                    return MapResult(hr, mode, load);
                }

                if (policyFailure is { Passed: false } failure)
                {
                    return failure;
                }

                return policyFailure ?? new Outcome(true, false, null);
            }
        }
    }

    private static Outcome ReadChainAndCheck(nint stateData)
    {
        if (stateData == 0)
        {
            return new Outcome(false, false, "signature verification produced no state");
        }

        nint providerData = NativeWTHelperProvDataFromStateData(stateData);
        if (providerData == 0)
        {
            return new Outcome(false, false, "signature verification produced no provider data");
        }

        nint signer = NativeWTHelperGetProvSignerFromChain(providerData, 0, 0, 0);
        if (signer == 0)
        {
            return new Outcome(false, false, "signature verification produced no signer");
        }

        var chain = new List<X509Certificate2>();
        try
        {
            for (uint index = 0; index < 64; index++)
            {
                nint providerCertificate = NativeWTHelperGetProvCertFromChain(signer, index);
                if (providerCertificate == 0)
                {
                    break;
                }

                nint certContext = Marshal.ReadIntPtr(providerCertificate, IntPtr.Size == 8 ? 8 : 4);
                if (certContext == 0)
                {
                    break;
                }

                int encoding = Marshal.ReadInt32(certContext);
                nint encodedPointer = Marshal.ReadIntPtr(certContext, IntPtr.Size == 8 ? 8 : 4);
                int encodedLength = Marshal.ReadInt32(certContext, IntPtr.Size == 8 ? 16 : 8);
                if (encoding == 0 || encodedPointer == 0 || encodedLength <= 0)
                {
                    break;
                }

                byte[] encoded = new byte[encodedLength];
                Marshal.Copy(encodedPointer, encoded, 0, encodedLength);
                chain.Add(X509CertificateLoader.LoadCertificate(encoded));
            }

            string? cause = CheckPolicy(chain);
            return cause is null
                ? new Outcome(true, false, null)
                : new Outcome(false, false, cause);
        }
        catch (CryptographicException ex)
        {
            return new Outcome(false, false, "signature chain could not be decoded: " + ex.Message);
        }
        finally
        {
            foreach (X509Certificate2 certificate in chain)
            {
                certificate.Dispose();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        internal uint Size;
        internal nint FilePath;
        internal nint FileHandle;
        internal nint KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        internal uint Size;
        internal nint PolicyCallbackData;
        internal nint SipClientData;
        internal uint UiChoice;
        internal uint RevocationChecks;
        internal uint UnionChoice;
        internal nint File;
        internal uint StateAction;
        internal nint StateData;
        internal nint UrlReference;
        internal uint ProviderFlags;
        internal uint UiContext;
        internal nint SignatureSettings;
    }

    [LibraryImport("wintrust.dll", EntryPoint = "WinVerifyTrust", SetLastError = true)]
    private static unsafe partial int NativeWinVerifyTrust(nint hwnd, Guid* actionId, nint data);

    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperProvDataFromStateData")]
    private static partial nint NativeWTHelperProvDataFromStateData(nint stateData);

    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperGetProvSignerFromChain")]
    private static partial nint NativeWTHelperGetProvSignerFromChain(
        nint providerData, uint index, int counterSigner, uint counterSignerIndex);

    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperGetProvCertFromChain")]
    private static partial nint NativeWTHelperGetProvCertFromChain(nint signer, uint index);
}
