using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
internal static partial class ChildNative
{
    internal static bool TryLoadAndFreeKernel32()
    {
        bool loaded = NativeLibrary.TryLoad("kernel32.dll", out nint handle);
        if (loaded)
        {
            NativeLibrary.Free(handle);
        }

        return loaded;
    }

    internal static int LoadBare(string name, out bool loaded)
    {
        nint module = LoadLibraryW(name);
        if (module != 0)
        {
            loaded = true;
            return 0;
        }

        loaded = false;
        return Marshal.GetLastPInvokeError();
    }

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryW(string name);
}
