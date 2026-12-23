using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ghcp.CodecTests.Platform;

/// <summary>
/// The host facts the approval console's standard-error writer needs: the platform
/// guard keeps every OS check and native lookup inside a Platform folder.
/// </summary>
internal static partial class StandardErrorProbe
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint ShareReadWrite = 0x00000003;
    private const uint TextModeBuffer = 1;
    private const int GetFlags = 3;
    private const int NonBlockingLinux = 0x800;
    private const int NonBlockingMacOs = 0x0004;
    private static readonly nint InvalidHandle = -1;

    /// <summary>True when this host runs the Windows writer at all.</summary>
    public static bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>The NUL device: a character device that is not a console.</summary>
    public static SafeFileHandle OpenNul() => File.OpenHandle("NUL", FileMode.Open, FileAccess.Write);

    /// <summary>
    /// True when a descriptor carries O_NONBLOCK. F_GETFL takes no variadic argument, so this import
    /// matches the native declaration on every supported host.
    /// </summary>
    public static bool IsNonBlocking(nint descriptor)
    {
        int flags = GetFileFlags(checked((int)descriptor), GetFlags);
        if (flags < 0)
        {
            throw new IOException($"fcntl(F_GETFL) failed (errno {Marshal.GetLastPInvokeError()})");
        }

        return (flags & (OperatingSystem.IsMacOS() ? NonBlockingMacOs : NonBlockingLinux)) != 0;
    }

    /// <summary>
    /// A console screen buffer: a character device that reports a console mode, so the writer takes
    /// its UTF-16 <c>WriteConsoleW</c> path. Invalid when the test host has no console attached.
    /// </summary>
    public static SafeFileHandle OpenConsoleScreenBuffer()
    {
        nint handle = CreateConsoleScreenBuffer(
            GenericRead | GenericWrite, ShareReadWrite, 0, TextModeBuffer, 0);
        return new SafeFileHandle(handle == 0 ? InvalidHandle : handle, ownsHandle: true);
    }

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

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateConsoleScreenBuffer(uint access, uint shareMode, nint security, uint flags, nint data);

    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int GetFileFlags(int descriptor, int command);
}
