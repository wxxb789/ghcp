using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ghcp.CodecTests.Platform;

/// <summary>
/// The Windows-only facts the approval console's standard-error writer needs from this host: the
/// platform guard keeps every OS check and native lookup inside a Platform folder.
/// </summary>
internal static class StandardErrorProbe
{
    /// <summary>True when this host runs the Windows writer at all.</summary>
    public static bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>The NUL device: a character device that is not a console.</summary>
    public static SafeFileHandle OpenNul() => File.OpenHandle("NUL", FileMode.Open, FileAccess.Write);

    /// <summary>True when kernel32 exports the UTF-16 console write that the console path names.</summary>
    public static bool HasWriteConsoleW()
    {
        nint kernel32 = NativeLibrary.Load("kernel32.dll");
        try
        {
            return NativeLibrary.TryGetExport(kernel32, "WriteConsoleW", out nint export) && export != 0;
        }
        finally
        {
            NativeLibrary.Free(kernel32);
        }
    }
}
