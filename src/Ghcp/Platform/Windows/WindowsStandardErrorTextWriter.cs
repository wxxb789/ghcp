using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsStandardErrorTextWriter : StandardErrorTextWriter
{
    private const int StandardErrorHandle = -12;
    private const uint FileTypeChar = 2;
    private const int Broken = 109;
    private const int NoData = 232;

    private readonly nint _handle;
    private readonly bool _console;

    public WindowsStandardErrorTextWriter()
        : this(GetStdHandle(StandardErrorHandle))
    {
    }

    internal WindowsStandardErrorTextWriter(nint handle)
    {
        // A missing handle is not refused here: the first prompt write fails, so the process still
        // starts and every approval is rejected instead of the whole run aborting at construction.
        _handle = handle;
        _console = GetFileType(handle) == FileTypeChar;
    }

    protected override unsafe void WriteChars(ReadOnlySpan<char> chars)
    {
        if (!_console)
        {
            // A redirected stderr is a byte stream: the same BOM-less UTF-8 the Unix writer sends.
            WriteEncoded(chars);
            return;
        }

        // A console handle takes UTF-16 and rejects raw UTF-8 bytes.
        while (!chars.IsEmpty)
        {
            uint written;
            fixed (char* buffer = chars)
            {
                if (WriteConsole(_handle, buffer, (uint)chars.Length, &written, 0) == 0)
                {
                    throw new IOException($"cannot write to the console (error {Marshal.GetLastPInvokeError()})");
                }
            }

            if (written == 0)
            {
                throw new IOException("the console accepted no characters");
            }

            chars = chars[(int)written..];
        }
    }

    protected override unsafe void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            uint written;
            fixed (byte* buffer = bytes)
            {
                if (WriteFile(_handle, buffer, (uint)bytes.Length, &written, 0) == 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    // A broken pipe or a closed pipe is stderr gone: the prompt never reached the
                    // operator, and refusing beats waiting for an answer nobody can see.
                    throw new IOException(error is Broken or NoData
                        ? "standard error is a closed pipe"
                        : $"cannot write to standard error (error {error})");
                }
            }

            if (written == 0)
            {
                throw new IOException("standard error accepted no bytes");
            }

            bytes = bytes[(int)written..];
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(nint handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int WriteConsole(nint handle, char* buffer, uint length, uint* written, nint reserved);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int WriteFile(nint handle, byte* buffer, uint length, uint* written, nint overlapped);
}
