using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ghcp.Platform.Windows;
using TUnit.Core.Enums;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
public sealed class MsalRuntimePathPolicyTests
{
    private static SecurityIdentifier LocalAdministrator() =>
        new RawSecurityDescriptor("O:LAD:").Owner!;

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task BuiltinAdministratorProfileChainPasses(CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        string[] vectors =
        [
            "O:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;LA)",
            @"O:LAD:AI(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;FA;;;LA)",
            @"O:BAD:AI(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;FA;;;LA)",
        ];
        foreach (string sddl in vectors)
        {
            await Assert.That(MsalRuntimePathSecurity.EvaluateAncestor(
                new RawSecurityDescriptor(sddl), la)).IsNull();
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task LocalAdministratorAliasIsNotTrustedForOtherUsers(CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        var rejection = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor("O:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;LA)"),
            new SecurityIdentifier("S-1-5-21-1-2-3-1001"));
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!.Check).IsEqualTo("ace-dangerous-rights");
        await Assert.That(rejection.Sid).IsEqualTo(la);
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments("BU")]
    [Arguments("WD")]
    [Arguments("AU")]
    [Arguments("IU")]
    public async Task ProfileWritableByBroadGroupIsRefused(string group, CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        string expected = group switch
        {
            "BU" => "S-1-5-32-545",
            "WD" => "S-1-1-0",
            "AU" => "S-1-5-11",
            "IU" => "S-1-5-4",
            _ => throw new ArgumentOutOfRangeException(nameof(group)),
        };
        var rejection = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor(
                $"O:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;LA)(A;OICI;0x001301BF;;;{group})"),
            la);
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!.Check).IsEqualTo("ace-dangerous-rights");
        await Assert.That(rejection.Sid).IsEqualTo(new SecurityIdentifier(expected));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task UntrustedOwnerIsRefused(CancellationToken ct)
    {
        var rejection = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor("O:BUD:P(A;OICI;FA;;;SY)"), LocalAdministrator());
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!.Check).IsEqualTo("owner-untrusted");
        await Assert.That(rejection.Sid).IsEqualTo(new SecurityIdentifier("S-1-5-32-545"));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task NullDaclIsRefused(CancellationToken ct)
    {
        var rejection = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor("O:SYD:NO_ACCESS_CONTROL"), LocalAdministrator());
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!.Check).IsEqualTo("null-dacl");
        await Assert.That(rejection.Sid).IsNull();
        await Assert.That(rejection.Mask).IsEqualTo(0u);
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task EffectiveCreatorOwnerFailsClosedInheritOnlyPasses(CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        var effective = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor("O:SYD:(A;;FA;;;CO)"), la);
        await Assert.That(effective).IsNotNull();
        var inheritOnly = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor("O:SYD:(A;OICIIO;FA;;;CO)"), la);
        await Assert.That(inheritOnly).IsNull();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task UnknownAceIsRefused(CancellationToken ct)
    {
        var acl = new RawAcl(2, 1);
        acl.InsertAce(0, new CommonAce(
            AceFlags.None,
            AceQualifier.SystemAudit,
            0x001F01FF,
            new SecurityIdentifier("S-1-5-11"),
            false,
            null));
        var descriptor = new RawSecurityDescriptor(
            ControlFlags.DiscretionaryAclPresent,
            new SecurityIdentifier(MsalRuntimePathSecurity.SystemSid),
            null,
            null,
            acl);
        var rejection = MsalRuntimePathSecurity.EvaluateAncestor(descriptor, LocalAdministrator());
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!.Check).IsEqualTo("ace-unknown");
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task OwnerRightsFollowsOwner(CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        await Assert.That(MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor("O:SYD:(A;;FA;;;OW)"), la)).IsNull();
        var rejection = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor("O:BUD:(A;;FA;;;OW)"), la);
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!.Check).IsEqualTo("owner-untrusted");
        await Assert.That(rejection.Sid).IsEqualTo(new SecurityIdentifier("S-1-5-32-545"));
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task NativeDirectoryAcceptsAliasedUserAndRefusesAdministratorsOwner(CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        await Assert.That(MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
            "O:LAD:PAI(A;OICI;FA;;;LA)(A;OICI;FA;;;SY)", la.Value)).IsTrue();
        await Assert.That(MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
            "O:BAD:PAI(A;OICI;FA;;;LA)(A;OICI;FA;;;SY)", la.Value)).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task NativeDirectoryRequiresFullControlAndInheritanceOnEveryAllowedAce(CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        string user = la.Value;
        string system = MsalRuntimePathSecurity.SystemSid;
        string prefix = $"O:{user}G:SYD:PAI";
        bool Trusted(string userAce) =>
            MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
                $"{prefix}{userAce}(A;OICI;FA;;;{system})", user);

        await Assert.That(Trusted($"(A;OICI;FA;;;{user})")).IsTrue();
        await Assert.That(Trusted($"(A;OICI;GA;;;{user})")).IsTrue();
        await Assert.That(Trusted($"(A;OICI;0x00120089;;;{user})")).IsFalse();
        await Assert.That(Trusted($"(A;OICI;0x001301BF;;;{user})")).IsFalse();
        await Assert.That(Trusted($"(A;;FA;;;{user})")).IsFalse();
        await Assert.That(Trusted($"(A;OICIIO;FA;;;{user})")).IsFalse();
        await Assert.That(Trusted($"(A;OICINP;FA;;;{user})")).IsFalse();
        await Assert.That(MsalRuntimePathSecurity.IsNativeDirectoryTrusted(
            $"{prefix}(A;OICI;FA;;;{user})(A;OICI;0x001301BF;;;{system})", user)).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ProtectedDirectorySecuritySetsOwnerToCurrentUser(CancellationToken ct)
    {
        SecurityIdentifier la = LocalAdministrator();
        DirectorySecurity security = MsalRuntimePathSecurity.BuildProtectedDirectorySecurity(la);
        await Assert.That(security.GetOwner(typeof(SecurityIdentifier))).IsEqualTo(la);
        await Assert.That(security.AreAccessRulesProtected).IsTrue();
        string inheritance = (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit).ToString();
        string[] actual = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Select(rule =>
                $"{((SecurityIdentifier)rule.IdentityReference).Value}|{rule.AccessControlType}|{rule.FileSystemRights}|{rule.InheritanceFlags}|{rule.PropagationFlags}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] expected = new[]
        {
            $"{la.Value}|{AccessControlType.Allow}|{FileSystemRights.FullControl}|{inheritance}|{PropagationFlags.None}",
            $"{new SecurityIdentifier(MsalRuntimePathSecurity.SystemSid).Value}|{AccessControlType.Allow}|{FileSystemRights.FullControl}|{inheritance}|{PropagationFlags.None}",
        }.Order(StringComparer.Ordinal).ToArray();
        await Assert.That(actual.SequenceEqual(expected)).IsTrue();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task RejectionMessageNamesCheckSidAndPath(CancellationToken ct)
    {
        var rejection = MsalRuntimePathSecurity.EvaluateAncestor(
            new RawSecurityDescriptor(
                "O:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;LA)(A;OICI;0x001301BF;;;BU)"),
            LocalAdministrator());
        await Assert.That(rejection).IsNotNull();
        string message = MsalRuntimePathSecurity.FormatAncestorRejection(@"C:\x", rejection!);
        await Assert.That(message).IsEqualTo(
            @"MSALRuntime path rejected: ancestor C:\x: ace-dangerous-rights " +
            "trustee=S-1-5-32-545 (builtin-users) mask=0x001301BF");
    }
}
