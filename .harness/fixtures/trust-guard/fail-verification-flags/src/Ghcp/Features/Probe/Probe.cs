using System.Security.Cryptography.X509Certificates;

namespace Ghcp.Features.Probe;

public static class Probe
{
    public static X509VerificationFlags Flags => X509VerificationFlags.NoFlag;
}
