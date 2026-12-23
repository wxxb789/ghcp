using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static partial class NativeLibrarySearch
{
    [LibraryImport("kernel32.dll", EntryPoint = "SetDefaultDllDirectories", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetDefaultDllDirectories(uint directoryFlags);
}
