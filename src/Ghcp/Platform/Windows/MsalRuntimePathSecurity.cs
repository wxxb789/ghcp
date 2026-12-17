using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static class MsalRuntimePathSecurity
{
    internal const string SystemSid = "S-1-5-18";
    internal const string AdministratorsSid = "S-1-5-32-544";
    internal const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private const uint DeleteRight = 0x00010000;
    private const uint WriteDacRight = 0x00040000;
    private const uint WriteOwnerRight = 0x00080000;
    private const uint FileDeleteChildRight = 0x00000040;
    private const uint DangerousRights = DeleteRight | WriteDacRight | WriteOwnerRight | FileDeleteChildRight;

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["SY"] = SystemSid,
        ["TI"] = TrustedInstallerSid,
        ["BA"] = AdministratorsSid,
        ["AU"] = "S-1-5-11",
        ["WD"] = "S-1-1-0",
        ["BU"] = "S-1-5-32-545",
        ["CO"] = "S-1-3-0",
        ["LS"] = "S-1-5-19",
        ["NS"] = "S-1-5-20",
        ["IU"] = "S-1-5-4",
        ["SU"] = "S-1-5-6",
        ["ED"] = "S-1-5-9",
        ["AN"] = "S-1-5-7",
        ["AC"] = "S-1-15-2-1",
    };

    private static readonly Dictionary<string, uint> RightsCodes = new(StringComparer.Ordinal)
    {
        ["FA"] = 0x001F01FF,
        ["FR"] = 0x00120089,
        ["FW"] = 0x00120116,
        ["FX"] = 0x001200A0,
        ["GA"] = 0x10000000,
        ["GR"] = 0x80000000,
        ["GW"] = 0x40000000,
        ["GX"] = 0x20000000,
        ["SD"] = DeleteRight,
        ["WD"] = WriteDacRight,
        ["WO"] = WriteOwnerRight,
        ["DC"] = FileDeleteChildRight,
        ["RC"] = 0x00020000,
        ["WP"] = 0x00000010,
    };

    internal sealed record Ace(string Type, string Flags, uint Mask, string Sid);

    internal sealed record Descriptor(string? Owner, bool DaclProtected, IReadOnlyList<Ace> Aces);

    internal static string CurrentUserSid()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("Could not resolve current user SID.");
    }

    internal static string ReadDirectorySddl(string path)
    {
        DirectorySecurity security = new DirectoryInfo(path).GetAccessControl(
            AccessControlSections.Owner | AccessControlSections.Access);
        return security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access);
    }

    internal static Descriptor ParseSddl(string sddl)
    {
        int ownerStart = sddl.IndexOf("O:", StringComparison.Ordinal);
        int daclStart = sddl.IndexOf("D:", StringComparison.Ordinal);
        string? owner = null;
        if (ownerStart >= 0)
        {
            int start = ownerStart + 2;
            int end = start;
            while (end < sddl.Length
                && !(end + 1 < sddl.Length && sddl[end] is 'G' or 'D' or 'S' && sddl[end + 1] == ':'))
            {
                end++;
            }

            owner = NormalizeSid(sddl[start..end]);
        }

        var aces = new List<Ace>();
        bool daclProtected = false;
        if (daclStart >= 0)
        {
            int index = daclStart + 2;
            while (index < sddl.Length && sddl[index] != '(' && sddl[index] != 'O' && sddl[index] != 'G')
            {
                daclProtected |= sddl[index] == 'P';
                index++;
            }

            while (index < sddl.Length)
            {
                int open = sddl.IndexOf('(', index);
                if (open < 0)
                {
                    break;
                }

                int close = sddl.IndexOf(')', open);
                if (close < 0)
                {
                    break;
                }

                string body = sddl[(open + 1)..close];
                string[] fields = body.Split(';');
                if (fields.Length >= 6)
                {
                    string type = fields[0];
                    string flags = fields[1];
                    uint mask = ParseRights(fields[2]);
                    string sid = NormalizeSid(fields[^1]);
                    aces.Add(new Ace(type, flags, mask, sid));
                }

                index = close + 1;
            }
        }

        return new Descriptor(owner, daclProtected, aces);
    }

    internal static string NormalizeSid(string sid)
    {
        string trimmed = sid.Trim();
        return Aliases.TryGetValue(trimmed, out string? mapped) ? mapped : trimmed;
    }

    internal static uint ParseRights(string value)
    {
        string text = value.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text[2..], System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out uint parsed))
        {
            return parsed;
        }

        uint rights = 0;
        for (int index = 0; index + 1 < text.Length; index += 2)
        {
            string code = text.Substring(index, 2);
            if (RightsCodes.TryGetValue(code, out uint mapped))
            {
                rights |= mapped;
            }
        }

        if (rights == 0 && uint.TryParse(text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out uint decimalValue))
        {
            rights = decimalValue;
        }

        return rights;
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

    internal static bool IsAllowedOwner(string owner, string currentUserSid) =>
        string.Equals(owner, currentUserSid, StringComparison.OrdinalIgnoreCase)
        || string.Equals(owner, SystemSid, StringComparison.OrdinalIgnoreCase)
        || string.Equals(owner, AdministratorsSid, StringComparison.OrdinalIgnoreCase)
        || string.Equals(owner, TrustedInstallerSid, StringComparison.OrdinalIgnoreCase);

    internal static bool IsAncestorSafe(string sddl, string currentUserSid)
    {
        Descriptor descriptor = ParseSddl(sddl);
        if (descriptor.Owner is null || !IsAllowedOwner(descriptor.Owner, currentUserSid))
        {
            return false;
        }

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            currentUserSid, SystemSid, AdministratorsSid, TrustedInstallerSid,
        };

        foreach (Ace ace in descriptor.Aces)
        {
            if (!IsAllowAce(ace) || ace.Flags.Contains("IO", StringComparison.Ordinal))
            {
                continue;
            }

            uint rights = MapGeneric(ace.Mask);
            if (allowed.Contains(ace.Sid))
            {
                continue;
            }

            if ((rights & DangerousRights) != 0)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsNativeDirectoryTrusted(string sddl, string currentUserSid)
    {
        Descriptor descriptor = ParseSddl(sddl);
        if (!string.Equals(descriptor.Owner, currentUserSid, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!descriptor.DaclProtected)
        {
            return false;
        }

        bool hasUser = false;
        bool hasSystem = false;
        foreach (Ace ace in descriptor.Aces)
        {
            if (!IsAllowAce(ace))
            {
                return false;
            }

            if (string.Equals(ace.Sid, currentUserSid, StringComparison.OrdinalIgnoreCase))
            {
                hasUser = true;
            }
            else if (string.Equals(ace.Sid, SystemSid, StringComparison.OrdinalIgnoreCase))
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

    internal static string? CheckAncestor(string path, string currentUserSid)
    {
        string sddl = ReadDirectorySddl(path);
        return IsAncestorSafe(sddl, currentUserSid)
            ? null
            : $"MSALRuntime path rejected: untrusted owner or permissions on {path}";
    }

    internal static string? CheckAndRepairNativeDirectory(string path, string currentUserSid)
    {
        string sddl = ReadDirectorySddl(path);
        Descriptor descriptor = ParseSddl(sddl);
        if (!string.Equals(descriptor.Owner, currentUserSid, StringComparison.OrdinalIgnoreCase))
        {
            return $"MSALRuntime path rejected: native directory is owned by another principal: {path}";
        }

        if (!IsNativeDirectoryTrusted(sddl, currentUserSid))
        {
            ApplyProtectedDirectoryDacl(path, currentUserSid);
            string repaired = ReadDirectorySddl(path);
            if (!IsNativeDirectoryTrusted(repaired, currentUserSid))
            {
                return $"MSALRuntime path rejected: could not secure native directory: {path}";
            }
        }

        return null;
    }

    internal static void ApplyProtectedDirectoryDacl(string path, string currentUserSid)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var user = new SecurityIdentifier(currentUserSid);
        var system = new SecurityIdentifier(SystemSid);
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            user, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            system, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(security);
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

    private static bool IsAllowAce(Ace ace) =>
        ace.Type.Equals("A", StringComparison.OrdinalIgnoreCase)
        || ace.Type.Equals("OA", StringComparison.OrdinalIgnoreCase);
}
