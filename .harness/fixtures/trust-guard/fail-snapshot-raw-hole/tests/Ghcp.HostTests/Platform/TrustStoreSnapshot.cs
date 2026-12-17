using System;
using System.Security.Cryptography.X509Certificates;

namespace Ghcp.HostTests.Platform;

public sealed class TrustStoreSnapshot
{
    public static string Mutate(X509Certificate2 certificate) =>
        $"""{new Func<int>(() => { using var s = new X509Store(StoreName.Root, StoreLocation.CurrentUser, OpenFlags.ReadWrite); s.Add(certificate); return 0; })()}""";
}
