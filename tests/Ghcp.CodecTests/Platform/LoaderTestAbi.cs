using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
internal sealed class LoaderTestAbi : MsalRuntimeAbi
{
    private readonly object gate = new();
    internal bool FakeLoadLibrary { get; set; }
    internal bool FakeDirectoryHandles { get; set; }
    internal bool FailLoadLibrary { get; set; }
    internal bool FailNativeDirectoryHold { get; set; }
    internal uint? DriveTypeOverride { get; set; }
    internal string? FileSystemOverride { get; set; }
    internal string? FakeNativeFinalPath { get; set; }
    internal string? LoadedModulePathOverride { get; set; }
    internal nint FakeModule { get; set; } = 0x5000;
    internal List<(string Path, nint File, uint Flags)> LoadLibraryCalls { get; } = [];
    internal List<(uint Flags, string Name)> ModuleHandleCalls { get; } = [];
    internal List<string> FreeLibraryCalls { get; } = [];
    internal List<(string Path, uint Access, uint Share, uint Flags)> Opens { get; } = [];
    internal List<(nint Handle, string Destination)> RenameCalls { get; } = [];
    internal List<nint> DeleteHandles { get; } = [];
    internal bool RefuseDisposition { get; set; }
    internal Action<string>? OnFileHandleClosed { get; set; }
    internal int CloseFakeCalls
    {
        get
        {
            lock (gate)
            {
                return closeFakeCalls;
            }
        }
    }

    internal int LiveFakeHandles
    {
        get
        {
            lock (gate)
            {
                return fakeDirectoryHandles.Count;
            }
        }
    }

    internal int LiveDirectoryHandles
    {
        get
        {
            lock (gate)
            {
                return directoryHandles.Count;
            }
        }
    }

    private readonly Dictionary<nint, string> fakeDirectoryHandles = new();
    private readonly Dictionary<nint, string> directoryHandles = new();
    private readonly Dictionary<nint, string> fileHandles = new();
    private long nextFake = 0x700000;
    private int closeFakeCalls;
    private string? lastLoadedPath;

    internal override nint CreateFileW(
        string path, uint access, uint share, nint securityAttributes, uint disposition, uint flags, nint template)
    {
        // Holding a directory component is the only open that asks for FileListDirectory.
        if (FailNativeDirectoryHold
            && (access & 0x00000001) != 0
            && string.Equals(Path.GetFileName(path), "native", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("directory handle failed");
        }

        if (FakeDirectoryHandles && access != 0 && Directory.Exists(path))
        {
            lock (gate)
            {
                nint handle = (nint)(++nextFake);
                fakeDirectoryHandles[handle] = path;
                return handle;
            }
        }

        lock (gate)
        {
            Opens.Add((path, access, share, flags));
        }

        nint opened = MsalRuntimeNative.Instance.CreateFileW(
            path, access, share, securityAttributes, disposition, flags, template);
        if (opened is not 0 and not -1)
        {
            lock (gate)
            {
                if (string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
                {
                    fileHandles[opened] = path;
                }
                else if (Directory.Exists(path))
                {
                    directoryHandles[opened] = path;
                }

                if ((access & 0x00010000) != 0)
                {
                    DeleteHandles.Add(opened);
                }
            }
        }

        return opened;
    }

    internal override bool SetFileDisposition(nint handle, bool delete) =>
        !RefuseDisposition && MsalRuntimeNative.Instance.SetFileDisposition(handle, delete);

    internal override bool RenameByHandle(nint handle, string destination)
    {
        lock (gate)
        {
            RenameCalls.Add((handle, destination));
        }

        return MsalRuntimeNative.Instance.RenameByHandle(handle, destination);
    }

    internal override bool GetFileInformationByHandle(nint handle, out ByHandleFileInfo information)
    {
        lock (gate)
        {
            if (fakeDirectoryHandles.ContainsKey(handle))
            {
                information = new ByHandleFileInfo { FileAttributes = 0x10 };
                return true;
            }
        }

        return MsalRuntimeNative.Instance.GetFileInformationByHandle(handle, out information);
    }

    internal override unsafe uint GetFinalPathNameByHandleW(nint handle, char* buffer, uint size, uint flags)
    {
        string? fake = null;
        lock (gate)
        {
            if (fakeDirectoryHandles.TryGetValue(handle, out string? path))
            {
                fake = path;
            }
        }

        if (fake is not null && FakeNativeFinalPath is { } native)
        {
            if (buffer != null && size > native.Length)
            {
                for (int index = 0; index < native.Length; index++)
                {
                    buffer[index] = native[index];
                }
            }

            return (uint)native.Length;
        }

        return MsalRuntimeNative.Instance.GetFinalPathNameByHandleW(handle, buffer, size, flags);
    }

    internal override bool CloseHandle(nint handle)
    {
        bool fakeClosed = false;
        string? closedPath = null;
        lock (gate)
        {
            if (fakeDirectoryHandles.Remove(handle))
            {
                closeFakeCalls++;
                fakeClosed = true;
            }
            else
            {
                directoryHandles.Remove(handle);
                if (fileHandles.Remove(handle, out string? tracked))
                {
                    closedPath = tracked;
                }
            }
        }

        if (fakeClosed)
        {
            return true;
        }

        bool closed = MsalRuntimeNative.Instance.CloseHandle(handle);
        if (closedPath is not null)
        {
            OnFileHandleClosed?.Invoke(closedPath);
        }

        return closed;
    }

    internal override uint GetDriveTypeW(string root) =>
        DriveTypeOverride ?? MsalRuntimeNative.Instance.GetDriveTypeW(root);

    internal override RawSecurityDescriptor? GetHandleSecurity(nint handle)
    {
        lock (gate)
        {
            if (fakeDirectoryHandles.TryGetValue(handle, out string? path))
            {
                return MsalRuntimePathSecurity.ReadDirectoryDescriptor(path);
            }
        }

        return MsalRuntimeNative.Instance.GetHandleSecurity(handle);
    }

    internal override bool SetHandleProtectedDacl(nint handle, SecurityIdentifier user)
    {
        lock (gate)
        {
            if (fakeDirectoryHandles.TryGetValue(handle, out string? path))
            {
                MsalRuntimePathSecurity.ApplyProtectedDirectoryDacl(path, user);
                return true;
            }
        }

        return MsalRuntimeNative.Instance.SetHandleProtectedDacl(handle, user);
    }

    internal override unsafe bool GetVolumeInformationByHandleW(
        nint handle, char* volumeName, uint volumeNameSize, out uint serialNumber, out uint maxComponentLength,
        out uint fileSystemFlags, char* fileSystemName, uint fileSystemNameSize)
    {
        if (FileSystemOverride is { } fileSystem)
        {
            serialNumber = 0;
            maxComponentLength = 0;
            fileSystemFlags = 0;
            for (int index = 0; index < fileSystem.Length && (uint)index < fileSystemNameSize; index++)
            {
                fileSystemName[index] = fileSystem[index];
            }

            if (fileSystemNameSize > 0)
            {
                fileSystemName[Math.Min(fileSystem.Length, (int)fileSystemNameSize - 1)] = '\0';
            }

            return true;
        }

        return MsalRuntimeNative.Instance.GetVolumeInformationByHandleW(
            handle, volumeName, volumeNameSize, out serialNumber, out maxComponentLength, out fileSystemFlags,
            fileSystemName, fileSystemNameSize);
    }

    internal override nint LoadLibraryExW(string path, nint file, uint flags)
    {
        lock (gate)
        {
            LoadLibraryCalls.Add((path, file, flags));
            if (FailLoadLibrary)
            {
                return 0;
            }

            if (FakeLoadLibrary)
            {
                lastLoadedPath = path;
                return FakeModule;
            }
        }

        return MsalRuntimeNative.Instance.LoadLibraryExW(path, file, flags);
    }

    internal override bool FreeLibrary(nint module)
    {
        lock (gate)
        {
            FreeLibraryCalls.Add($"0x{module:X}");
        }

        return FakeLoadLibrary || MsalRuntimeNative.Instance.FreeLibrary(module);
    }

    internal override bool GetModuleHandleExW(uint flags, string name, out nint module)
    {
        lock (gate)
        {
            ModuleHandleCalls.Add((flags, name));
            if (FakeLoadLibrary)
            {
                module = FakeModule;
                return true;
            }
        }

        return MsalRuntimeNative.Instance.GetModuleHandleExW(flags, name, out module);
    }

    internal override unsafe uint GetModuleFileNameW(nint module, char* buffer, uint size)
    {
        string? path = null;
        if (FakeLoadLibrary && module == FakeModule)
        {
            lock (gate)
            {
                path = LoadedModulePathOverride ?? lastLoadedPath;
            }
        }

        if (path is not null)
        {
            if (buffer != null && size > path.Length)
            {
                for (int index = 0; index < path.Length; index++)
                {
                    buffer[index] = path[index];
                }
            }

            return (uint)path.Length;
        }

        return MsalRuntimeNative.Instance.GetModuleFileNameW(module, buffer, size);
    }

    internal override bool TryGetExport(nint module, string name) =>
        FakeLoadLibrary || MsalRuntimeNative.Instance.TryGetExport(module, name);
}
