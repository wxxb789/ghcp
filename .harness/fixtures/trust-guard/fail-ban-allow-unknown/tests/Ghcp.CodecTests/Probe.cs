using System.Security.Cryptography.X509Certificates;

namespace Ghcp.CodecTests;

public static class Probe
{
    public static X509VerificationFlags Flag = X509VerificationFlags.AllowUnknownCertificateAuthority;
}
