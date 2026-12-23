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
    private const int WriteTimeoutMilliseconds = 250;
    private const int CancelAttempts = 1_000;
    private const uint ThreadTerminate = 0x0001;

    private readonly nint _handle;
    private readonly TimeProvider _clock;
    private readonly bool _console;
    private readonly bool _boundedByteWrite;
    private volatile bool _handleCompromised;

    public WindowsStandardErrorTextWriter()
        : this(GetStdHandle(StandardErrorHandle), TimeProvider.System)
    {
    }

    internal WindowsStandardErrorTextWriter(nint handle, TimeProvider? clock = null)
    {
        // A missing handle is not refused here: the first prompt write fails, so the process still
        // starts and every approval is rejected instead of the whole run aborting at construction.
        _handle = handle;
        _clock = clock ?? TimeProvider.System;
        uint type = handle is 0 or -1 ? 0 : GetFileType(handle);
        // Only a readable console handle reports a console mode for WriteConsoleW. A write-only
        // CONOUT$ console handle (which lacks GENERIC_READ so GetConsoleMode fails) and pipes are
        // both FileTypeChar/FileTypePipe and can block WriteFile indefinitely, so bound both.
        _console = type == FileTypeChar && GetConsoleMode(handle, out _) != 0;
        _boundedByteWrite = type is FileTypePipe or FileTypeChar;
    }

    protected override unsafe void WriteChars(ReadOnlySpan<char> chars)
    {
        if (!_console)
        {
            // A redirected stderr is a byte stream: the same BOM-less UTF-8 the Unix writer sends.
            WriteEncoded(chars);
            return;
        }

        // Even a real console handle can block WriteConsoleW indefinitely when Conhost pauses output
        // (e.g. text selection or scrollbar drag), which would wedge the FIFO approval queue. Bound
        // the whole write with one shared deadline and mark compromised if any chunk already wrote.
        long deadline = Deadline();
        bool anyWritten = false;
        while (!chars.IsEmpty)
        {
            int remaining = RemainingMilliseconds(deadline);
            uint written = WriteConsoleChunk(chars, remaining, anyWritten);
            if (written == 0)
            {
                if (anyWritten)
                {
                    _handleCompromised = true;
                }

                throw new IOException("the console accepted no characters");
            }

            anyWritten = true;
            chars = chars[(int)written..];
        }
    }

    private uint WriteConsoleChunk(ReadOnlySpan<char> chars, int timeoutMilliseconds, bool priorWritten)
    {
        if (_handleCompromised || timeoutMilliseconds <= 0)
        {
            if (priorWritten)
            {
                _handleCompromised = true;
            }

            throw new IOException("standard error console output is paused");
        }

        var write = new ConsoleWrite(_handle, chars.ToArray());
        var worker = new Thread(write.Run) { IsBackground = true, Name = "ghcp-standard-error-console" };
        worker.Start();
        if (!worker.Join(timeoutMilliseconds))
        {
            bool exited = EndBlockedWrite(write, worker);
            if (!exited || priorWritten || write.Written > 0)
            {
                _handleCompromised = true;
            }

            throw new IOException("standard error console output is paused");
        }

        if (write.Error != 0)
        {
            if (priorWritten || write.Written > 0)
            {
                _handleCompromised = true;
            }

            throw new IOException($"cannot write to the console (error {write.Error})");
        }

        return write.Written;
    }

    protected override unsafe void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        if (!_boundedByteWrite)
        {
            while (!bytes.IsEmpty)
            {
                uint written = WriteFileChunk(bytes);
                if (written == 0)
                {
                    throw new IOException("standard error accepted no bytes");
                }

                bytes = bytes[(int)written..];
            }

            return;
        }

        long deadline = Deadline();
        bool anyWritten = false;
        while (!bytes.IsEmpty)
        {
            uint written = WritePipeChunk(bytes, RemainingMilliseconds(deadline), anyWritten);
            if (written == 0)
            {
                if (anyWritten)
                {
                    _handleCompromised = true;
                }

                throw new IOException("standard error accepted no bytes");
            }

            anyWritten = true;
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

    private uint WritePipeChunk(ReadOnlySpan<byte> bytes, int timeoutMilliseconds, bool priorWritten)
    {
        if (_handleCompromised || timeoutMilliseconds <= 0)
        {
            // A prior timed-out pipe write could not be confirmed stopped: refuse all further prompts
            // on this pipe rather than spawning another blocked worker or interleaving a late prompt.
            if (priorWritten)
            {
                _handleCompromised = true;
            }

            throw new IOException("standard error is a pipe that is not being drained");
        }

        // A pipe whose reader stopped draining blocks WriteFile forever, which would hang the
        // approval queue on a prompt nobody can consume; a stalled pipe fails closed instead. The
        // worker pins its own copy, so a write that outlives the timeout never touches this frame.
        var write = new PipeWrite(_handle, bytes.ToArray());
        var worker = new Thread(write.Run) { IsBackground = true, Name = "ghcp-standard-error" };
        worker.Start();
        if (!worker.Join(timeoutMilliseconds))
        {
            // Cancel the blocked write on the worker's own thread. If the worker did not confirm exit,
            // or if its WriteFile raced with CancelSynchronousIo and already delivered bytes to the
            // pipe, mark the pipe compromised so no subsequent prompt can interleave with a late or
            // partially-delivered prompt on the same handle.
            bool exited = EndBlockedWrite(write, worker);
            if (!exited || priorWritten || write.Written > 0)
            {
                _handleCompromised = true;
            }

            throw new IOException("standard error is a pipe that is not being drained");
        }

        if (write.Error != 0)
        {
            if (priorWritten || write.Written > 0)
            {
                _handleCompromised = true;
            }

            throw Failure(write.Error);
        }

        return write.Written;
    }

    private long Deadline() =>
        _clock.GetTimestamp() + Math.Max(1L, (long)(_clock.TimestampFrequency * (WriteTimeoutMilliseconds / 1000.0)));

    private int RemainingMilliseconds(long deadline) =>
        (int)Math.Clamp((long)_clock.GetElapsedTime(_clock.GetTimestamp(), deadline).TotalMilliseconds, 0L, WriteTimeoutMilliseconds);

    /// <summary>
    /// Cancels the worker's blocked pipe write on the worker's own thread, so the rejected prompt is
    /// never delivered late and no worker thread is left behind.
    /// </summary>
    private static bool EndBlockedWrite(CancellableWrite write, Thread worker)
    {
        // A worker that has not entered WriteFile is stopped before it can start: this transition wins
        // over the worker's own, so the rejected prompt is never handed to the pipe at all.
        if (write.TryCancelStart())
        {
            return worker.Join(WriteTimeoutMilliseconds);
        }

        // The worker claimed its start after publishing its thread id, so that id is either visible now
        // or the worker already finished the write and left.
        nint thread = OpenThread(ThreadTerminate, 0, write.ThreadId);
        if (thread is 0)
        {
            return worker.Join(WriteTimeoutMilliseconds);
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
        return worker.Join(WriteTimeoutMilliseconds);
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

    private abstract class CancellableWrite
    {
        private const int Starting = 0;
        private const int Writing = 1;
        private const int Done = 2;
        private const int Canceled = 3;

        private int _state = Starting;
        private uint _threadId;

        public uint ThreadId => Volatile.Read(ref _threadId);

        public bool IsWriting => Volatile.Read(ref _state) == Writing;

        public bool TryCancelStart() => Interlocked.CompareExchange(ref _state, Canceled, Starting) == Starting;

        public uint Written { get; protected set; }

        public int Error { get; protected set; }

        public void Run()
        {
            Volatile.Write(ref _threadId, GetCurrentThreadId());
            if (Interlocked.CompareExchange(ref _state, Writing, Starting) != Starting)
            {
                return;
            }

            try
            {
                Execute();
            }
            finally
            {
                Volatile.Write(ref _state, Done);
            }
        }

        protected abstract void Execute();
    }

    /// <summary>One blocking pipe write on its own thread so a full pipe can be cancelled.</summary>
    private sealed class PipeWrite(nint handle, byte[] bytes) : CancellableWrite
    {
        protected override unsafe void Execute()
        {
            uint written = 0;
            fixed (byte* buffer = bytes)
            {
                if (WriteFile(handle, buffer, (uint)bytes.Length, &written, 0) == 0)
                {
                    Written = written;
                    Error = Marshal.GetLastPInvokeError();
                    return;
                }
            }

            Written = written;
        }
    }

    /// <summary>One blocking console write on its own thread so paused Conhost output can be cancelled.</summary>
    private sealed class ConsoleWrite(nint handle, char[] chars) : CancellableWrite
    {
        protected override unsafe void Execute()
        {
            uint written = 0;
            fixed (char* buffer = chars)
            {
                if (WriteConsole(handle, buffer, (uint)chars.Length, &written, 0) == 0)
                {
                    Written = written;
                    Error = Marshal.GetLastPInvokeError();
                    return;
                }
            }

            Written = written;
        }
    }
}
