using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsParentProcessName
{
    private const uint SnapshotProcesses = 0x00000002;
    private const int MaxPath = 260;

    internal static string? Read()
    {
        nint snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == -1)
        {
            return null;
        }

        try
        {
            uint currentPid = (uint)Environment.ProcessId;
            if (!FindProcess(snapshot, currentPid, out ProcessEntry current) || current.ParentProcessId == 0)
            {
                return null;
            }

            return FindProcess(snapshot, current.ParentProcessId, out ProcessEntry parent)
                ? new string(parent.ImageName)
                : null;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    private static bool FindProcess(nint snapshot, uint pid, out ProcessEntry entry)
    {
        entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
        fixed (ProcessEntry* item = &entry)
        {
            for (bool found = Process32First(snapshot, item); found; found = Process32Next(snapshot, item))
            {
                if (item->ProcessId == pid)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        public fixed char ImageName[MaxPath];
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32First(nint snapshot, ProcessEntry* entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32Next(nint snapshot, ProcessEntry* entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
