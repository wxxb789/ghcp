using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed class WindowsProcessStartHooks : IProcessStartHooks
{
    private const uint LoadLibrarySearchSystem32 = 0x00000800;
    private const uint LoadLibrarySearchUserDirs = 0x00000400;
    private static int resolverRegistered;

    public void RestrictDllSearch()
    {
        if (!NativeLibrarySearch.SetDefaultDllDirectories(
                LoadLibrarySearchSystem32 | LoadLibrarySearchUserDirs))
        {
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(), "SetDefaultDllDirectories failed to restrict DLL search");
        }
    }

    public void RegisterResolver()
    {
        if (Interlocked.CompareExchange(ref resolverRegistered, 1, 0) != 0)
        {
            return;
        }

        NativeLibrary.SetDllImportResolver(typeof(WindowsProcessStartHooks).Assembly, Resolve);
    }

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!MsalRuntimeLoader.IsRuntimeLibraryName(libraryName))
        {
            return 0;
        }

        return MsalRuntimeLoader.ResolveForProcess(libraryName);
    }
}
