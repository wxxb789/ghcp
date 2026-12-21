using IdentityAlias = Microsoft.Identity;

namespace Ghcp.Features.Probe;

internal static class DependencyReferences
{
    internal static int MemberAccess() => Microsoft.Identity.Client2.IdentityClientMarker.Marker;
    internal static int AliasAccess() => IdentityAlias.Client2.IdentityClientMarker.Marker;
    internal static string RawLiteral() => """mIcRoSoFt.iDeNtItY.cLiEnTfOo""";
    internal static string BenignLiteral() => """Microsoft.IdentityModel.Tokens""";
}
