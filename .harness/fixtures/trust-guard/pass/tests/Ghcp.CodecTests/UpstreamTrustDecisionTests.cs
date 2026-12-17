using System.Security.Cryptography.X509Certificates;

namespace Ghcp.CodecTests;

public sealed class UpstreamTrustDecisionTests
{
    public static bool IsDefault() => X509VerificationFlags.NoFlag == X509VerificationFlags.NoFlag;
}
