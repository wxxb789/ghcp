using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static partial class MsalRuntimePathSecurity
{
    internal const string SystemSid = "S-1-5-18";
    internal const string AdministratorsSid = "S-1-5-32-544";
    internal const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private const uint DeleteRight = 0x00010000;
    private const uint WriteDacRight = 0x00040000;
    private const uint WriteOwnerRight = 0x00080000;
    private const uint FileDeleteChildRight = 0x00000040;
    private const uint DangerousRights = DeleteRight | WriteDacRight | WriteOwnerRight | FileDeleteChildRight;
    private const uint FullControlRights = 0x001F01FF;
    private const AceFlags RequiredInheritance = AceFlags.ContainerInherit | AceFlags.ObjectInherit;
    private const uint SeFileObject = 1;
    private const uint OwnerSecurityInformation = 1;
    private const uint DaclSecurityInformation = 4;
    private const uint ProtectedDaclSecurityInformation = 0x80000000;
    private const uint SddlRevision1 = 1;
    private const uint FileReadAttributes = 0x00000080;
    private const uint ShareReadWriteDelete = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint DriveFixed = 3;

    private static readonly SecurityIdentifier SystemSidValue = new(SystemSid);
    private static readonly SecurityIdentifier AdministratorsSidValue = new(AdministratorsSid);
    private static readonly SecurityIdentifier TrustedInstallerSidValue = new(TrustedInstallerSid);
    private static readonly SecurityIdentifier OwnerRightsSidValue = new("S-1-3-4");
    private static readonly SecurityIdentifier CreatorOwnerSidValue = new("S-1-3-0");
    private static readonly SecurityIdentifier CreatorGroupSidValue = new("S-1-3-1");

    internal sealed record Rejection(string Check, SecurityIdentifier? Sid, uint Mask);

    internal static string CurrentUserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("Could not resolve current user SID.");
    }

    internal static RawSecurityDescriptor ReadDirectoryDescriptor(string path)
    {
        DirectorySecurity security = new DirectoryInfo(path).GetAccessControl(
            AccessControlSections.Owner | AccessControlSections.Access);
        return new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
    }

    internal static Rejection? EvaluateAncestor(RawSecurityDescriptor descriptor, SecurityIdentifier user)
    {
        RawAcl? acl = descriptor.DiscretionaryAcl;
        if (acl is null)
        {
            return new Rejection("null-dacl", null, 0);
        }

        SecurityIdentifier? owner = descriptor.Owner;
        if (owner is null)
        {
            return new Rejection("owner-missing", null, 0);
        }

        if (!IsTrusted(owner, user))
        {
            return new Rejection("owner-untrusted", owner, 0);
        }

        for (int index = 0; index < acl.Count; index++)
        {
            GenericAce generic = acl[index];
            if ((generic.AceFlags & AceFlags.InheritOnly) != 0)
            {
                continue;
            }

            if (generic is not (CommonAce or ObjectAce) || generic is not QualifiedAce qualified)
            {
                return new Rejection("ace-unknown", null, 0);
            }

            if (qualified.AceQualifier == AceQualifier.AccessDenied)
            {
                continue;
            }

            if (qualified.AceQualifier != AceQualifier.AccessAllowed)
            {
                return new Rejection("ace-unknown", null, 0);
            }

            SecurityIdentifier trustee = qualified.SecurityIdentifier;
            if (trustee == OwnerRightsSidValue)
            {
                trustee = owner;
            }
            else if (trustee == CreatorOwnerSidValue || trustee == CreatorGroupSidValue)
            {
                return new Rejection("ace-dangerous-rights", trustee, MapGeneric((uint)qualified.AccessMask));
            }

            if (IsTrusted(trustee, user))
            {
                continue;
            }

            uint rights = MapGeneric((uint)qualified.AccessMask);
            if ((rights & DangerousRights) != 0)
            {
                return new Rejection("ace-dangerous-rights", trustee, rights);
            }
        }

        return null;
    }

    internal static uint MapGeneric(uint rights)
    {
        uint mapped = rights;
        if ((rights & 0x10000000) != 0)
        {
            mapped |= 0x001F01FF;
        }

        if ((rights & 0x80000000) != 0)
        {
            mapped |= 0x00120089;
        }

        if ((rights & 0x40000000) != 0)
        {
            mapped |= 0x00120116;
        }

        if ((rights & 0x20000000) != 0)
        {
            mapped |= 0x001200A0;
        }

        return mapped;
    }

    internal static bool IsAncestorSafe(string sddl, string currentUserSid) =>
        EvaluateAncestor(new RawSecurityDescriptor(sddl), new SecurityIdentifier(currentUserSid)) is null;

    internal static bool IsNativeDirectoryTrusted(string sddl, string currentUserSid) =>
        IsNativeDirectoryTrusted(new RawSecurityDescriptor(sddl), new SecurityIdentifier(currentUserSid));

    internal static bool IsNativeDirectoryTrusted(RawSecurityDescriptor descriptor, SecurityIdentifier user)
    {
        RawAcl? acl = descriptor.DiscretionaryAcl;
        if (acl is null || descriptor.Owner != user)
        {
            return false;
        }

        if ((descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0)
        {
            return false;
        }

        bool hasUser = false;
        bool hasSystem = false;
        for (int index = 0; index < acl.Count; index++)
        {
            GenericAce generic = acl[index];
            if (generic is not (CommonAce or ObjectAce)
                || generic is not QualifiedAce qualified
                || qualified.AceQualifier != AceQualifier.AccessAllowed)
            {
                return false;
            }

            AceFlags flags = generic.AceFlags;
            if ((flags & AceFlags.InheritOnly) != 0
                || (flags & RequiredInheritance) != RequiredInheritance
                || (flags & AceFlags.NoPropagateInherit) != 0
                || (MapGeneric((uint)qualified.AccessMask) & FullControlRights) != FullControlRights)
            {
                return false;
            }

            SecurityIdentifier trustee = qualified.SecurityIdentifier;
            if (trustee == user)
            {
                hasUser = true;
            }
            else if (trustee == SystemSidValue)
            {
                hasSystem = true;
            }
            else
            {
                return false;
            }
        }

        return hasUser && hasSystem;
    }

    internal static string FormatAncestorRejection(string path, Rejection rejection)
    {
        string detail = rejection.Check switch
        {
            "owner-untrusted" when rejection.Sid is not null =>
                $" owner={DescribeSid(rejection.Sid)}",
            "ace-dangerous-rights" when rejection.Sid is not null =>
                $" trustee={DescribeSid(rejection.Sid)} mask=0x{rejection.Mask:X8}",
            _ => string.Empty,
        };
        return $"MSALRuntime path rejected: ancestor {path}: {rejection.Check}{detail}";
    }

    internal static string? CheckAncestor(string path, string currentUserSid)
    {
        RawSecurityDescriptor descriptor = ReadDirectoryDescriptor(path);
        Rejection? rejection = EvaluateAncestor(descriptor, new SecurityIdentifier(currentUserSid));
        return rejection is null ? null : FormatAncestorRejection(path, rejection);
    }

    internal static string? CheckLocalVolume(MsalRuntimeAbi abi, string fullPath, string root)
    {
        if (string.IsNullOrEmpty(root) || root.Length < 3 || root[1] != ':'
            || fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return "MSALRuntime path rejected: non-local native path";
        }

        if (abi.GetDriveTypeW(root) != DriveFixed)
        {
            return "MSALRuntime path rejected: volume is not a fixed local drive";
        }

        nint volumeHandle = abi.CreateFileW(
            root, 0, ShareReadWriteDelete, 0, OpenExisting, FlagBackupSemantics, 0);
        if (volumeHandle == 0 || volumeHandle == -1)
        {
            return "MSALRuntime path rejected: cannot open volume root";
        }

        try
        {
            unsafe
            {
                var buffer = new char[64];
                fixed (char* name = buffer)
                {
                    if (!abi.GetVolumeInformationByHandleW(
                            volumeHandle, null, 0, out _, out _, out _, name, (uint)buffer.Length))
                    {
                        return "MSALRuntime path rejected: cannot query volume file system";
                    }

                    string fileSystem = new string(name);
                    if (!fileSystem.Equals("NTFS", StringComparison.OrdinalIgnoreCase)
                        && !fileSystem.Equals("ReFS", StringComparison.OrdinalIgnoreCase))
                    {
                        return $"MSALRuntime path rejected: unsupported file system {fileSystem}";
                    }
                }
            }

            return null;
        }
        finally
        {
            abi.CloseHandle(volumeHandle);
        }
    }

    internal static string? CheckHandleAncestor(
        MsalRuntimeAbi abi, nint handle, string path, string currentUserSid)
    {
        RawSecurityDescriptor? descriptor = abi.GetHandleSecurity(handle);
        if (descriptor is null)
        {
            return $"MSALRuntime path rejected: could not read security descriptor: {path}";
        }

        Rejection? rejection = EvaluateAncestor(descriptor, new SecurityIdentifier(currentUserSid));
        return rejection is null ? null : FormatAncestorRejection(path, rejection);
    }

    internal static string? CheckAndRepairNativeDirectory(
        MsalRuntimeAbi abi, nint handle, string path, string currentUserSid)
    {
        var user = new SecurityIdentifier(currentUserSid);
        string failure = $"MSALRuntime path rejected: could not secure native directory: {path}";
        try
        {
            if (CheckNativeDirectoryOwner(abi, handle, path, currentUserSid) is { } ownerError)
            {
                return ownerError;
            }

            RawSecurityDescriptor? descriptor = abi.GetHandleSecurity(handle);
            if (descriptor is null)
            {
                return failure;
            }

            if (!IsNativeDirectoryTrusted(descriptor, user))
            {
                if (!abi.SetHandleProtectedDacl(handle, user))
                {
                    return failure;
                }

                descriptor = abi.GetHandleSecurity(handle);
                if (descriptor is null || !IsNativeDirectoryTrusted(descriptor, user))
                {
                    return failure;
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PrivilegeNotHeldException)
        {
            return failure;
        }
    }

    internal static string? CheckNativeDirectoryOwner(
        MsalRuntimeAbi abi, nint handle, string path, string currentUserSid)
    {
        var user = new SecurityIdentifier(currentUserSid);
        RawSecurityDescriptor? descriptor = abi.GetHandleSecurity(handle);
        if (descriptor is null)
        {
            return $"MSALRuntime path rejected: could not secure native directory: {path}";
        }

        if (descriptor.Owner is null || descriptor.Owner != user)
        {
            string owner = descriptor.Owner is { } ownerSid ? DescribeSid(ownerSid) : "missing";
            return $"MSALRuntime path rejected: native directory is owned by another principal: " +
                $"owner={owner} current={DescribeSid(user)} path={path}";
        }

        return null;
    }

    /// <summary>
    /// Verifies a native directory's DACL without writing anything: a read-only report names the install
    /// that would repair an unsafe descriptor instead of repairing it. A descriptor that cannot be read is
    /// reported the same way, so a report never touches what it could not inspect.
    /// </summary>
    internal static string? CheckNativeDirectoryDacl(
        MsalRuntimeAbi abi, nint handle, string path, string currentUserSid)
    {
        var user = new SecurityIdentifier(currentUserSid);
        try
        {
            RawSecurityDescriptor? descriptor = abi.GetHandleSecurity(handle);
            if (descriptor is null)
            {
                return $"MSALRuntime path rejected: could not read native directory security: {path}";
            }

            return IsNativeDirectoryTrusted(descriptor, user)
                ? null
                : $"MSALRuntime path rejected: native directory permissions are not protected: {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PrivilegeNotHeldException)
        {
            return $"MSALRuntime path rejected: could not read native directory security: {path}";
        }
    }

    internal static RawSecurityDescriptor? ReadHandleDescriptor(nint handle)
    {
        uint result = NativeGetSecurityInfo(
            handle, SeFileObject, OwnerSecurityInformation | DaclSecurityInformation,
            out _, out _, out _, out _, out nint descriptor);
        if (result != 0 || descriptor == 0)
        {
            return null;
        }

        try
        {
            uint length = NativeGetSecurityDescriptorLength(descriptor);
            if (length == 0 || length > int.MaxValue)
            {
                return null;
            }

            var bytes = new byte[length];
            Marshal.Copy(descriptor, bytes, 0, (int)length);
            return new RawSecurityDescriptor(bytes, 0);
        }
        finally
        {
            _ = NativeLocalFree(descriptor);
        }
    }

    internal static bool ApplyHandleProtectedDacl(nint handle, SecurityIdentifier user)
    {
        DirectorySecurity security = BuildProtectedDirectoryDacl(user);
        string sddl = security.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        if (NativeConvertStringSecurityDescriptorToSecurityDescriptor(
                sddl, SddlRevision1, out nint descriptor, out _) == 0)
        {
            return false;
        }

        try
        {
            if (NativeGetSecurityDescriptorDacl(descriptor, out int present, out nint dacl, out _) == 0
                || present == 0
                || dacl == 0)
            {
                return false;
            }

            return NativeSetSecurityInfo(
                handle, SeFileObject, DaclSecurityInformation | ProtectedDaclSecurityInformation,
                0, 0, dacl, 0) == 0;
        }
        finally
        {
            _ = NativeLocalFree(descriptor);
        }
    }

    internal static DirectorySecurity BuildProtectedDirectorySecurity(SecurityIdentifier user)
    {
        DirectorySecurity security = BuildProtectedDirectoryDacl(user);
        security.SetOwner(user);
        return security;
    }

    private static DirectorySecurity BuildProtectedDirectoryDacl(SecurityIdentifier user)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            user, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            SystemSidValue, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    internal static void CreateProtectedDirectory(string path, SecurityIdentifier user)
    {
        new DirectoryInfo(path).Create(BuildProtectedDirectorySecurity(user));
    }

    internal static void ApplyProtectedDirectoryDacl(string path, SecurityIdentifier user)
    {
        new DirectoryInfo(path).SetAccessControl(BuildProtectedDirectoryDacl(user));
    }

    internal static bool IsReparsePoint(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsTrusted(SecurityIdentifier sid, SecurityIdentifier user) =>
        sid == user
        || sid == SystemSidValue
        || sid == AdministratorsSidValue
        || sid == TrustedInstallerSidValue;

    private static string DescribeSid(SecurityIdentifier sid) =>
        $"{sid.Value} ({DescribeKind(sid.Value)})";

    private static string DescribeKind(string sid)
    {
        if (string.Equals(sid, SystemSid, StringComparison.OrdinalIgnoreCase))
        {
            return "system";
        }

        if (string.Equals(sid, AdministratorsSid, StringComparison.OrdinalIgnoreCase))
        {
            return "builtin-administrators";
        }

        if (string.Equals(sid, TrustedInstallerSid, StringComparison.OrdinalIgnoreCase))
        {
            return "trusted-installer";
        }

        return sid.ToUpperInvariant() switch
        {
            "S-1-1-0" => "everyone",
            "S-1-5-11" => "authenticated-users",
            "S-1-5-32-545" => "builtin-users",
            "S-1-5-4" => "interactive",
            "S-1-3-0" => "creator-owner",
            "S-1-3-1" => "creator-group",
            "S-1-3-4" => "owner-rights",
            _ when sid.StartsWith("S-1-15-", StringComparison.OrdinalIgnoreCase) => "app-package",
            _ when sid.StartsWith("S-1-5-80-", StringComparison.OrdinalIgnoreCase) => "service",
            _ when sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) => "local-or-domain-account",
            _ => "other",
        };
    }

    [LibraryImport("advapi32.dll", EntryPoint = "GetSecurityInfo", SetLastError = true)]
    private static partial uint NativeGetSecurityInfo(
        nint handle, uint objectType, uint securityInfo, out nint owner, out nint group, out nint dacl,
        out nint sacl, out nint securityDescriptor);

    [LibraryImport("advapi32.dll", EntryPoint = "GetSecurityDescriptorLength")]
    private static partial uint NativeGetSecurityDescriptorLength(nint securityDescriptor);

    [LibraryImport("advapi32.dll", EntryPoint = "SetSecurityInfo", SetLastError = true)]
    private static partial uint NativeSetSecurityInfo(
        nint handle, uint objectType, uint securityInfo, nint owner, nint group, nint dacl, nint sacl);

    [LibraryImport(
        "advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW",
        SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int NativeConvertStringSecurityDescriptorToSecurityDescriptor(
        string sddl, uint revision, out nint securityDescriptor, out uint size);

    [LibraryImport("advapi32.dll", EntryPoint = "GetSecurityDescriptorDacl", SetLastError = true)]
    private static partial int NativeGetSecurityDescriptorDacl(
        nint securityDescriptor, out int daclPresent, out nint dacl, out int daclDefaulted);

    [LibraryImport("kernel32.dll", EntryPoint = "LocalFree", SetLastError = true)]
    private static partial nint NativeLocalFree(nint memory);
}
