using System.Runtime.Versioning;
using Ghcp.Platform.Windows;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
internal sealed class LoaderTestAbi : MsalRuntimeAbi
{
    internal bool FakeLoadLibrary { get; set; }
    internal bool FakeDirectoryHandles { get; set; }
    internal bool FailLoadLibrary { get; set; }
    internal uint? DriveTypeOverride { get; set; }
    internal string? FileSystemOverride { get; set; }
    internal string? FakeNativeFinalPath { get; set; }
    internal string? LoadedModulePathOverride { get; set; }
    internal nint FakeModule { get; set; } = 0x5000;
    internal List<(string Path, nint File, uint Flags)> LoadLibraryCalls { get; } = [];
    internal List<(uint Flags, string Name)> ModuleHandleCalls { get; } = [];
    internal List<string> FreeLibraryCalls { get; } = [];
    internal int CloseFakeCalls { get; private set; }
    internal int LiveFakeHandles => fakeDirectoryHandles.Count;
    private readonly Dictionary<nint, string> fakeDirectoryHandles = new();
    private long nextFake = 0x700000;
    private string? lastLoadedPath;

    internal override nint CreateFileW(
        string path, uint access, uint share, nint securityAttributes, uint disposition, uint flags, nint template)
    {
        if (FakeDirectoryHandles && access != 0 && Directory.Exists(path))
        {
            nint handle = (nint)(++nextFake);
            fakeDirectoryHandles[handle] = path;
            return handle;
        }

        return MsalRuntimeNative.Instance.CreateFileW(path, access, share, securityAttributes, disposition, flags, template);
    }

    internal override bool GetFileInformationByHandle(nint handle, out ByHandleFileInfo information)
    {
        if (fakeDirectoryHandles.ContainsKey(handle))
        {
            information = new ByHandleFileInfo { FileAttributes = 0x10 };
            return true;
        }

        return MsalRuntimeNative.Instance.GetFileInformationByHandle(handle, out information);
    }

    internal override unsafe uint GetFinalPathNameByHandleW(nint handle, char* buffer, uint size, uint flags)
    {
        if (fakeDirectoryHandles.TryGetValue(handle, out string? path) && FakeNativeFinalPath is { } fake)
        {
            if (buffer != null && size > fake.Length)
            {
                for (int index = 0; index < fake.Length; index++)
                {
                    buffer[index] = fake[index];
                }
            }

            return (uint)fake.Length;
        }

        return MsalRuntimeNative.Instance.GetFinalPathNameByHandleW(handle, buffer, size, flags);
    }

    internal override bool CloseHandle(nint handle)
    {
        if (fakeDirectoryHandles.Remove(handle))
        {
            CloseFakeCalls++;
            return true;
        }

        return MsalRuntimeNative.Instance.CloseHandle(handle);
    }

    internal override uint GetDriveTypeW(string root) =>
        DriveTypeOverride ?? MsalRuntimeNative.Instance.GetDriveTypeW(root);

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

        return MsalRuntimeNative.Instance.LoadLibraryExW(path, file, flags);
    }

    internal override bool FreeLibrary(nint module)
    {
        FreeLibraryCalls.Add($"0x{module:X}");
        return FakeLoadLibrary || MsalRuntimeNative.Instance.FreeLibrary(module);
    }

    internal override bool GetModuleHandleExW(uint flags, string name, out nint module)
    {
        ModuleHandleCalls.Add((flags, name));
        if (FakeLoadLibrary)
        {
            module = FakeModule;
            return true;
        }

        return MsalRuntimeNative.Instance.GetModuleHandleExW(flags, name, out module);
    }

    internal override unsafe uint GetModuleFileNameW(nint module, char* buffer, uint size)
    {
        if (FakeLoadLibrary && module == FakeModule && (LoadedModulePathOverride ?? lastLoadedPath) is { } path)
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
