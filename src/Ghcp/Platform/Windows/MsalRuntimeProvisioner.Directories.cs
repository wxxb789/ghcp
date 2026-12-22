using System.Runtime.Versioning;
using System.Security.Principal;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    private const uint FileReadAttributes = 0x00000080;
    private const uint ReadControl = 0x00020000;
    private const uint WriteDac = 0x00040000;
    private const uint ShareRead = 0x00000001;
    private const uint ShareWrite = 0x00000002;
    private const uint ShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const uint AttributeReparsePoint = 0x00000400;

    private string? EnsureDirectories()
    {
        try
        {
            string currentUser = MsalRuntimePathSecurity.CurrentUserSid();
            string? validation = ValidateExistingAncestors(currentUser);
            if (validation is not null)
            {
                return validation;
            }

            Directory.CreateDirectory(appDirectory);

            // The first walk skipped every component that did not exist yet, and the created ones carry
            // whatever access control their parent inherits. Re-walk now that they exist, before `native`
            // or a staged download can be placed below them.
            if (ValidateExistingAncestors(currentUser) is { } created)
            {
                return created;
            }

            var user = new SecurityIdentifier(currentUser);
            foreach (string directory in NativeDirectories())
            {
                if (Directory.Exists(directory))
                {
                    if (PrepareExistingNativeDirectory(directory, currentUser) is { } error)
                    {
                        return error;
                    }
                }
                else
                {
                    MsalRuntimePathSecurity.CreateProtectedDirectory(directory, user);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.AccessControl.PrivilegeNotHeldException)
        {
            return "native directory could not be prepared: " + ex.Message;
        }
    }

    private string[] NativeDirectories()
    {
        string native = NativeDirectory;
        return
        [
            native,
            Path.Combine(native, "msalruntime"),
            Path.Combine(native, "msalruntime", MsalRuntimePins.Version),
            Path.GetDirectoryName(FinalPath)!,
        ];
    }

    private string? ValidateExistingAncestors(string currentUser)
    {
        string fullApp = Path.GetFullPath(appDirectory);
        string root = Path.GetPathRoot(fullApp) ?? "";
        if (MsalRuntimePathSecurity.CheckLocalVolume(abi, fullApp, root) is { } volumeError)
        {
            return volumeError;
        }

        var components = new List<(string Path, bool Native)> { (root, false) };
        string relative = fullApp[root.Length..];
        string current = root;
        foreach (string segment in relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            components.Add((current, false));
        }

        foreach (string directory in NativeDirectories())
        {
            components.Add((directory, true));
        }

        foreach ((string path, bool native) in components)
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"MSALRuntime path rejected: could not open component {path}";
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return $"MSALRuntime path rejected: reparse point in native path: {path}";
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                return $"MSALRuntime path rejected: component is not a directory: {path}";
            }

            uint share = native ? ShareRead | ShareWrite : ShareRead | ShareWrite | ShareDelete;
            nint handle = abi.CreateFileW(
                path, FileReadAttributes | ReadControl, share, 0, OpenExisting,
                FlagBackupSemantics | FlagOpenReparsePoint, 0);
            if (handle == 0 || handle == -1)
            {
                return $"MSALRuntime path rejected: could not open component {path}";
            }

            try
            {
                if (!abi.GetFileInformationByHandle(handle, out MsalRuntimeAbi.ByHandleFileInfo information))
                {
                    return $"MSALRuntime path rejected: could not read component {path}";
                }

                if ((information.FileAttributes & AttributeReparsePoint) != 0)
                {
                    return $"MSALRuntime path rejected: reparse point in native path: {path}";
                }

                string? securityError = native
                    ? MsalRuntimePathSecurity.CheckNativeDirectoryOwner(abi, handle, path, currentUser)
                    : MsalRuntimePathSecurity.CheckHandleAncestor(abi, handle, path, currentUser);
                if (securityError is not null)
                {
                    return securityError;
                }
            }
            finally
            {
                abi.CloseHandle(handle);
            }
        }

        return null;
    }

    private string? PrepareExistingNativeDirectory(string directory, string currentUser)
    {
        nint handle = abi.CreateFileW(
            directory, FileReadAttributes | ReadControl | WriteDac, ShareRead | ShareWrite, 0, OpenExisting,
            FlagBackupSemantics | FlagOpenReparsePoint, 0);
        if (handle == 0 || handle == -1)
        {
            handle = abi.CreateFileW(
                directory, FileReadAttributes | ReadControl, ShareRead | ShareWrite, 0, OpenExisting,
                FlagBackupSemantics | FlagOpenReparsePoint, 0);
        }

        if (handle == 0 || handle == -1)
        {
            return $"MSALRuntime path rejected: could not open component {directory}";
        }

        try
        {
            if (!abi.GetFileInformationByHandle(handle, out MsalRuntimeAbi.ByHandleFileInfo information))
            {
                return $"MSALRuntime path rejected: could not read component {directory}";
            }

            if ((information.FileAttributes & AttributeReparsePoint) != 0)
            {
                return $"MSALRuntime path rejected: reparse point in native path: {directory}";
            }

            return MsalRuntimePathSecurity.CheckAndRepairNativeDirectory(abi, handle, directory, currentUser);
        }
        finally
        {
            abi.CloseHandle(handle);
        }
    }
}
