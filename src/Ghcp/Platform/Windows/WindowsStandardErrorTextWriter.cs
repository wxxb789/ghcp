using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ghcp.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsStandardErrorTextWriter : StandardErrorTextWriter
{
    private const int StandardErrorHandle = -12;
    private const uint FileTypeChar = 2;
    private const uint FileTypePipe = 3;
    private const int Broken = 109;
    private const int NoData = 232;
    private const int PipeWriteTimeoutMilliseconds = 250;

    private readonly nint _handle;
    private readonly bool _console;
    private readonly bool _pipe;

    public WindowsStandardErrorTextWriter()
        : this(GetStdHandle(StandardErrorHandle))
    {
    }

    internal WindowsStandardErrorTextWriter(nint handle)
    {
        // A missing handle is not refused here: the first prompt write fails, so the process still
        // starts and every approval is rejected instead of the whole run aborting at construction.
        _handle = handle;
        uint type = handle is 0 or -1 ? 0 : GetFileType(handle);
        // NUL (`2>NUL`) is a character device without a console mode, and only a real console takes
        // UTF-16: a byte stream handed to WriteConsoleW would be refused. A pipe is write-bounded.
        _console = type == FileTypeChar && GetConsoleMode(handle, out _) != 0;
        _pipe = type == FileTypePipe;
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
            uint written = _pipe ? WritePipeChunk(bytes) : WriteFileChunk(bytes);
            if (written == 0)
            {
                throw new IOException("standard error accepted no bytes");
            }

            bytes = bytes[(int)written..];
        }
    }

    private unsafe uint WriteFileChunk(ReadOnlySpan<byte> bytes)
    {
        uint written;
        fixed (byte* buffer = bytes)
        {
            if (WriteFile(_handle, buffer, (uint)bytes.Length, &written, 0) == 0)
            {
                throw Failure(Marshal.GetLastPInvokeError());
            }
        }

        return written;
    }

    private uint WritePipeChunk(ReadOnlySpan<byte> bytes)
    {
        // A pipe whose reader stopped draining blocks WriteFile forever, which would hang the
        // approval queue on a prompt nobody can consume; a stalled pipe fails closed instead. The
        // worker pins its own copy, so a write that outlives the timeout never touches this frame.
        var write = new PipeWrite(_handle, bytes.ToArray());
        var worker = new Thread(write.Run) { IsBackground = true, Name = "ghcp-standard-error" };
        worker.Start();
        if (!worker.Join(PipeWriteTimeoutMilliseconds))
        {
            throw new IOException("standard error is a pipe that is not being drained");
        }

        if (write.Error != 0)
        {
            throw Failure(write.Error);
        }

        return write.Written;
    }

    private static IOException Failure(int error) =>
        // A broken pipe or a closed pipe is stderr gone: the prompt never reached the operator, and
        // refusing beats waiting for an answer nobody can see.
        error is Broken or NoData
            ? new IOException("standard error is a closed pipe")
            : new IOException($"cannot write to standard error (error {error})");

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(nint handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetConsoleMode(nint handle, out uint mode);

    // kernel32 exports no `WriteConsole` under ExactSpelling, so the entry point is named in full.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "WriteConsoleW", SetLastError = true)]
    private static unsafe partial int WriteConsole(nint handle, char* buffer, uint length, uint* written, nint reserved);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int WriteFile(nint handle, byte* buffer, uint length, uint* written, nint overlapped);

    /// <summary>One blocking pipe write on its own thread so a full pipe can be abandoned.</summary>
    private sealed class PipeWrite(nint handle, byte[] bytes)
    {
        public uint Written { get; private set; }

        public int Error { get; private set; }

        public unsafe void Run()
        {
            uint written;
            fixed (byte* buffer = bytes)
            {
                if (WriteFile(handle, buffer, (uint)bytes.Length, &written, 0) == 0)
                {
                    Error = Marshal.GetLastPInvokeError();
                    return;
                }
            }

            Written = written;
        }
    }
}
