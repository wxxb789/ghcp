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
    private const int ErrorNotFound = 1168;
    private const int PipeWriteTimeoutMilliseconds = 250;
    private const int CancelAttempts = 1_000;
    private const uint ThreadTerminate = 0x0001;

    private readonly nint _handle;
    private readonly bool _console;
    private readonly bool _pipe;
    private volatile bool _pipeCompromised;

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
        if (_pipeCompromised)
        {
            // A prior timed-out pipe write could not be confirmed stopped: refuse all further prompts
            // on this pipe rather than spawning another blocked worker or interleaving a late prompt.
            throw new IOException("standard error is a pipe that is not being drained");
        }

        // A pipe whose reader stopped draining blocks WriteFile forever, which would hang the
        // approval queue on a prompt nobody can consume; a stalled pipe fails closed instead. The
        // worker pins its own copy, so a write that outlives the timeout never touches this frame.
        var write = new PipeWrite(_handle, bytes.ToArray());
        var worker = new Thread(write.Run) { IsBackground = true, Name = "ghcp-standard-error" };
        worker.Start();
        if (!worker.Join(PipeWriteTimeoutMilliseconds))
        {
            // Cancel the blocked write on the worker's own thread. If the worker did not confirm exit,
            // or if its WriteFile raced with CancelSynchronousIo and already delivered bytes to the
            // pipe, mark the pipe compromised so no subsequent prompt can interleave with a late or
            // partially-delivered prompt on the same handle.
            bool exited = EndBlockedWrite(write, worker);
            if (!exited || write.Written > 0)
            {
                _pipeCompromised = true;
            }

            throw new IOException("standard error is a pipe that is not being drained");
        }

        if (write.Error != 0)
        {
            throw Failure(write.Error);
        }

        return write.Written;
    }

    /// <summary>
    /// Cancels the worker's blocked pipe write on the worker's own thread, so the rejected prompt is
    /// never delivered late and no worker thread is left behind.
    /// </summary>
    private static bool EndBlockedWrite(PipeWrite write, Thread worker)
    {
        // A worker that has not entered WriteFile is stopped before it can start: this transition wins
        // over the worker's own, so the rejected prompt is never handed to the pipe at all.
        if (write.TryCancelStart())
        {
            return worker.Join(PipeWriteTimeoutMilliseconds);
        }

        // The worker claimed its start after publishing its thread id, so that id is either visible now
        // or the worker already finished the write and left.
        nint thread = OpenThread(ThreadTerminate, 0, write.ThreadId);
        if (thread is 0)
        {
            return worker.Join(PipeWriteTimeoutMilliseconds);
        }

        try
        {
            // CancelSynchronousIo reports ERROR_NOT_FOUND until the worker is genuinely inside
            // WriteFile, so a single call can miss a write that starts a moment later. Retrying inside
            // a bounded number of attempts closes that gap; the worker publishes its start claim before
            // the syscall, so it cannot stay in this window for long.
            for (int attempt = 0; attempt < CancelAttempts; attempt++)
            {
                if (!write.IsWriting || CancelSynchronousIo(thread) != 0)
                {
                    break;
                }

                if (Marshal.GetLastPInvokeError() != ErrorNotFound)
                {
                    // A refusal other than "no I/O to cancel" cannot be retried away; the bounded wait
                    // below keeps the refusal from turning back into a hang.
                    break;
                }

                Thread.Yield();
            }
        }
        finally
        {
            CloseHandle(thread);
        }

        // A cancelled write returns at once; an abandoned one cannot keep the process alive, and this
        // wait is bounded so a refusal of the cancel never blocks the approval queue.
        return worker.Join(PipeWriteTimeoutMilliseconds);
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
    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenThread(uint access, int inheritHandle, uint threadId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int CancelSynchronousIo(nint threadHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int CloseHandle(nint handle);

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

    /// <summary>One blocking pipe write on its own thread so a full pipe can be cancelled.</summary>
    private sealed class PipeWrite(nint handle, byte[] bytes)
    {
        private const int Starting = 0;
        private const int Writing = 1;
        private const int Done = 2;
        private const int Canceled = 3;

        private int _state = Starting;
        private uint _threadId;

        /// <summary>The worker's native thread id, published before the write starts.</summary>
        public uint ThreadId => Volatile.Read(ref _threadId);

        /// <summary>True while the worker is inside the write or about to enter it.</summary>
        public bool IsWriting => Volatile.Read(ref _state) == Writing;

        /// <summary>
        /// Stops a worker that has not started writing; true when this caller won the start claim, so
        /// the worker returns without ever calling WriteFile.
        /// </summary>
        public bool TryCancelStart() => Interlocked.CompareExchange(ref _state, Canceled, Starting) == Starting;

        public uint Written { get; private set; }

        public int Error { get; private set; }

        public unsafe void Run()
        {
            // Published first so a caller that times out can find and cancel this thread.
            Volatile.Write(ref _threadId, GetCurrentThreadId());
            if (Interlocked.CompareExchange(ref _state, Writing, Starting) != Starting)
            {
                // The caller canceled the start: nothing may reach the pipe for a rejected prompt.
                return;
            }

            uint written;
            try
            {
                fixed (byte* buffer = bytes)
                {
                    if (WriteFile(handle, buffer, (uint)bytes.Length, &written, 0) == 0)
                    {
                        Error = Marshal.GetLastPInvokeError();
                        return;
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _state, Done);
            }

            Written = written;
        }
    }
}
