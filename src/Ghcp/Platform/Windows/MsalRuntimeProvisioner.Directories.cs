using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class MsalRuntimeProvisioner
{
    private const uint FileListDirectory = 0x00000001;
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

    /// <summary>
    /// Creates and verifies the native path chain one component at a time. Every component is reopened
    /// after it exists — an already-existing directory is never accepted on the strength of
    /// <see cref="MsalRuntimePathSecurity.CreateProtectedDirectory"/>, which silently keeps the access
    /// control of a directory a concurrent writer created first — and the verified handle is held, with a
    /// no-delete share, for the rest of the install.
    /// </summary>
    private string? EnsureDirectories(out MsalRuntimeInstallDirectories? held)
    {
        held = null;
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
            var directories = new MsalRuntimeInstallDirectories(abi);
            bool transferred = false;
            try
            {
                string? error = HoldComponent(directories, appDirectory, native: false, currentUser);
                if (error is not null)
                {
                    return error;
                }

                foreach (string directory in NativeDirectories())
                {
                    if (!Directory.Exists(directory))
                    {
                        MsalRuntimePathSecurity.CreateProtectedDirectory(directory, user);
                    }

                    error = HoldComponent(directories, directory, native: true, currentUser);
                    if (error is not null)
                    {
                        return error;
                    }
                }

                transferred = true;
                held = directories;
                return null;
            }
            finally
            {
                // Any failure after the first component, including one thrown while a later component is
                // created or opened, closes every handle already held instead of parking them.
                if (!transferred)
                {
                    directories.Dispose();
                }
            }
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

    /// <summary>
    /// Reopens one existing component, verifies it and keeps the handle. A native component additionally
    /// has its owner checked and its DACL repaired, so a directory that already existed with a looser
    /// descriptor is secured before anything is staged below it.
    /// </summary>
    private string? HoldComponent(
        MsalRuntimeInstallDirectories held, string path, bool native, string currentUser)
    {
        uint share = ShareRead | ShareWrite;
        uint access = FileListDirectory | FileReadAttributes | ReadControl;
        // Only a native component is DACL-repaired, so only it needs WriteDac. `appDirectory` and its
        // ancestors are verified through their descriptors and never modified, so demanding WriteDac
        // there would require a right the install never uses.
        nint handle = abi.CreateFileW(
            path, native ? access | WriteDac : access, share, 0, OpenExisting,
            FlagBackupSemantics | FlagOpenReparsePoint, 0);
        if ((handle == 0 || handle == -1) && native)
        {
            handle = abi.CreateFileW(
                path, access, share, 0, OpenExisting, FlagBackupSemantics | FlagOpenReparsePoint, 0);
        }

        if (handle == 0 || handle == -1)
        {
            return $"MSALRuntime path rejected: could not open component {path}";
        }

        bool kept = false;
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
                ? MsalRuntimePathSecurity.CheckAndRepairNativeDirectory(abi, handle, path, currentUser)
                : MsalRuntimePathSecurity.CheckHandleAncestor(abi, handle, path, currentUser);
            if (securityError is not null)
            {
                return securityError;
            }

            held.Add(handle);
            kept = true;
            return null;
        }
        finally
        {
            if (!kept)
            {
                abi.CloseHandle(handle);
            }
        }
    }

    private void CleanStaleTemporaryFiles(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string path in Directory.EnumerateFiles(directory, ".tmp-*"))
        {
            try
            {
                if (!IsAbandonedTemporaryFile(path))
                {
                    continue;
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                stream.Dispose();
                FileDeletion.TryDelete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private bool IsAbandonedTemporaryFile(string path)
    {
        ReadOnlySpan<char> name = Path.GetFileName(path).AsSpan(5);
        int separator = name.IndexOf('-');
        if (separator <= 0 || !int.TryParse(name[..separator], out int pid) || pid <= 0
            || !Guid.TryParseExact(name[(separator + 1)..], "N", out _))
        {
            // Unknown names cannot belong to a current installer; leave recent files alone.
            return time.GetUtcNow() - File.GetLastWriteTimeUtc(path) > fetchTimeout;
        }

        if (pid == Environment.ProcessId)
        {
            return false;
        }

        try
        {
            using Process owner = Process.GetProcessById(pid);
            return owner.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
