using System.Runtime.InteropServices;

namespace Ghcp.Platform.Unix;

internal sealed partial class UnixStandardErrorTextWriter : StandardErrorTextWriter
{
    private const int StandardErrorDescriptor = 2;
    private const int Interrupted = 4;
    private const int BrokenPipe = 32;
    private const int WouldBlockLinux = 11;
    private const int WouldBlockMacOs = 35;
    private const int GetFlags = 3;
    private const int SetFlags = 4;
    private const int AccessModeMask = 3;
    private const int ReadOnlyAccess = 0;
    private const int NonBlockingLinux = 0x800;
    private const int NonBlockingMacOs = 0x0004;
    private const int OpenWriteOnly = 1;
    private const int OpenNoControllingTerminalLinux = 0x100;
    private const int OpenNoControllingTerminalMacOs = 0x20000;
    private const int OpenCloseOnExecLinux = 0x80000;
    private const int OpenCloseOnExecMacOs = 0x1000000;
    // Linux TIOCGPTN (_IOR('T', 0x30, unsigned int)) succeeds ONLY on a PTY master fd, regardless
    // of the device node's name (so even a renamed cloning ptmx node is caught by kernel identity).
    private const nuint LinuxGetPtyNumber = 0x80045430;
    private const int WriteTimeoutMilliseconds = 250;
    private const short PollOut = 0x0004;
    private const short PollError = 0x0008;
    private const short PollHangUp = 0x0010;
    private const short PollInvalid = 0x0020;

    private static readonly bool OnMacOs = OperatingSystem.IsMacOS();

    // Darwin declares fcntl as variadic, and Apple's arm64 ABI passes every anonymous argument in an
    // 8-byte stack slot even when one of the first eight argument registers is still free. A fixed
    // three-parameter import would leave the argument in x2, where fcntl never looks for it.
    private static readonly bool OnDarwinArm64 =
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    private readonly int _descriptor;
    private readonly TimeProvider _clock;

    public UnixStandardErrorTextWriter()
        : this(StandardErrorDescriptor, TimeProvider.System)
    {
    }

    internal UnixStandardErrorTextWriter(int descriptor, TimeProvider? clock = null)
    {
        _descriptor = descriptor;
        _clock = clock ?? TimeProvider.System;
    }

    protected override void WriteChars(ReadOnlySpan<char> chars) => WriteEncoded(chars);

    protected override void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        long deadline = Deadline();
        // When stderr is a terminal, fd 0/1/2 typically share one open file description (login_tty):
        // toggling O_NONBLOCK on _descriptor directly would leak EAGAIN onto concurrent stdin/stdout
        // reads and writes! Require the original fd to actually be writable, then open an independent
        // O_NONBLOCK open file description for the same TTY path; if a terminal cannot be opened
        // independently (e.g. TIOCEXCL), fail closed rather than mutating the shared description.
        if (UnixTerminal.IsTerminal(_descriptor))
        {
            int currentFlags = FcntlGet(_descriptor, GetFlags);
            if (currentFlags < 0)
            {
                throw new IOException($"cannot read the standard error flags (errno {Marshal.GetLastPInvokeError()})");
            }

            if ((currentFlags & AccessModeMask) == ReadOnlyAccess)
            {
                throw new IOException("standard error is not writable");
            }

            int independent = OpenIndependentTerminal();
            try
            {
                WriteAll(independent, bytes, deadline);
                return;
            }
            finally
            {
                _ = Close(independent);
            }
        }

        int previousFlags = MakeNonBlocking();
        try
        {
            WriteAll(_descriptor, bytes, deadline);
        }
        finally
        {
            RestoreFlags(previousFlags);
        }
    }

    private unsafe int OpenIndependentTerminal()
    {
        if (!OnMacOs)
        {
            uint ptyNumber = 0;
            if (LinuxIoctl(_descriptor, LinuxGetPtyNumber, &ptyNumber) == 0)
            {
                throw new IOException("standard error is a PTY master device that cannot be reopened independently");
            }
        }

        byte* nameBuffer = stackalloc byte[1024];
        int nameError = TtyName(_descriptor, nameBuffer, 1024);
        if (nameError != 0)
        {
            throw new IOException($"cannot resolve standard error terminal path (errno {nameError})");
        }

        // Guard against reopening a cloning PTY master device (such as Linux /dev/ptmx or /dev/pts/ptmx),
        // where open() allocates a brand-new PTY pair instead of attaching to the existing terminal.
        ReadOnlySpan<byte> pathBytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(nameBuffer);
        if (pathBytes.EndsWith("/ptmx"u8) || pathBytes.SequenceEqual("/dev/ptc"u8))
        {
            throw new IOException("standard error is a PTY master device that cannot be reopened independently");
        }

        int flags = OpenWriteOnly
            | (OnMacOs ? NonBlockingMacOs : NonBlockingLinux)
            | (OnMacOs ? OpenNoControllingTerminalMacOs : OpenNoControllingTerminalLinux)
            | (OnMacOs ? OpenCloseOnExecMacOs : OpenCloseOnExecLinux);
        int descriptor = OpenPath(nameBuffer, flags);
        if (descriptor < 0)
        {
            throw new IOException($"cannot open standard error terminal non-blocking (errno {Marshal.GetLastPInvokeError()})");
        }

        // Verify the reopened fd is also NOT a newly allocated PTY master (e.g. a renamed cloning node).
        if (!OnMacOs)
        {
            uint reopenedPty = 0;
            if (LinuxIoctl(descriptor, LinuxGetPtyNumber, &reopenedPty) == 0)
            {
                _ = Close(descriptor);
                throw new IOException("standard error reopened as a new PTY master instead of the original terminal");
            }
        }

        return descriptor;
    }

    /// <summary>
    /// Writes every byte to a non-blocking descriptor, polling for room first within the absolute deadline.
    /// </summary>
    private unsafe void WriteAll(int targetDescriptor, ReadOnlySpan<byte> bytes, long deadline)
    {
        while (!bytes.IsEmpty)
        {
            WaitForSpace(targetDescriptor, deadline);

            nint written;
            fixed (byte* buffer = bytes)
            {
                written = Write(targetDescriptor, buffer, (nuint)bytes.Length);
            }

            if (written > 0)
            {
                bytes = bytes[(int)written..];
                continue;
            }

            int error = Marshal.GetLastPInvokeError();
            if (written < 0 && (error == Interrupted || error == WouldBlock))
            {
                // EINTR and EAGAIN are both "try again inside the budget": another writer filled the
                // pipe after the poll said it had room, and the non-blocking write refused at once.
                continue;
            }

            // A zero-length write and every other error, a broken pipe (EPIPE) included, mean the
            // prompt never reached the operator: returning quietly would wait for an answer nobody
            // saw.
            throw new IOException(error == BrokenPipe
                ? "standard error is a closed pipe"
                : $"cannot write to standard error (errno {error})");
        }
    }

    /// <summary>The instant the whole write must be finished by: the monotonic clock plus the budget.</summary>
    private long Deadline() =>
        _clock.GetTimestamp() + Math.Max(1L, (long)(_clock.TimestampFrequency * (WriteTimeoutMilliseconds / 1000.0)));

    private int Remaining(long deadline) =>
        (int)Math.Max(0L, _clock.GetElapsedTime(_clock.GetTimestamp(), deadline).TotalMilliseconds);

    /// <summary>
    /// Sets O_NONBLOCK on the redirected descriptor so a write can never block past the poll; the
    /// returned flags are the ones to restore, or -1 when the descriptor already was non-blocking.
    /// </summary>
    private int MakeNonBlocking()
    {
        int current = CurrentFlags();
        int flag = OnMacOs ? NonBlockingMacOs : NonBlockingLinux;
        if ((current & flag) != 0)
        {
            // Already non-blocking: the caller owns that choice, so the flags stay untouched.
            return -1;
        }

        if (ApplyFlags(current | flag) < 0)
        {
            throw new IOException($"cannot make standard error non-blocking (errno {Marshal.GetLastPInvokeError()})");
        }

        return current;
    }

    private void RestoreFlags(int previousFlags)
    {
        if (previousFlags < 0 || ApplyFlags(previousFlags) >= 0)
        {
            return;
        }

        throw new IOException($"cannot restore the standard error flags (errno {Marshal.GetLastPInvokeError()})");
    }

    /// <summary>Reads the descriptor's file status flags; F_GETFL carries no variadic argument.</summary>
    private int CurrentFlags()
    {
        int current = FcntlGet(_descriptor, GetFlags);
        if (current < 0)
        {
            throw new IOException($"cannot read the standard error flags (errno {Marshal.GetLastPInvokeError()})");
        }

        return current;
    }

    /// <summary>Sets the file status flags through the entry point whose ABI the host actually uses.</summary>
    private int ApplyFlags(int flags) =>
        OnDarwinArm64
            // Nine arguments: x0..x7 take the first eight, so the value itself lands at [sp], where
            // Darwin's va_arg reads the anonymous argument of fcntl(fd, cmd, ...).
            ? FcntlDarwinArm64(_descriptor, SetFlags, 0, 0, 0, 0, 0, 0, flags)
            : Fcntl(_descriptor, SetFlags, flags);

    private unsafe void WaitForSpace(int targetDescriptor, long deadline)
    {
        var descriptor = new PollDescriptor { Descriptor = targetDescriptor, Events = PollOut };
        while (true)
        {
            int remaining = Remaining(deadline);
            if (remaining <= 0)
            {
                throw new IOException("standard error is a pipe that is not being drained");
            }

            int ready = Poll(&descriptor, 1, remaining);
            if (ready < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == Interrupted)
                {
                    continue;
                }

                throw new IOException($"cannot poll standard error (errno {error})");
            }

            if (ready == 0)
            {
                throw new IOException("standard error is a pipe that is not being drained");
            }

            if ((descriptor.Revents & (PollError | PollHangUp | PollInvalid)) != 0)
            {
                throw new IOException("standard error is a closed pipe");
            }

            if ((descriptor.Revents & PollOut) != 0)
            {
                return;
            }

            throw new IOException("standard error is not writable");
        }
    }

    private static int WouldBlock => OnMacOs ? WouldBlockMacOs : WouldBlockLinux;

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint Write(int descriptor, byte* buffer, nuint count);

    // nfds_t is 32-bit on macOS and 64-bit on Linux; a single descriptor is identical either way.
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static unsafe partial int Poll(PollDescriptor* descriptors, nuint count, int timeoutMilliseconds);

    // F_GETFL has no third argument at all, so this import is ABI-correct on every supported host.
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int FcntlGet(int descriptor, int command);

    // Linux keeps a variadic integer argument in the third argument register on x64 and arm64, the
    // same place a fixed import puts it.
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int Fcntl(int descriptor, int command, int argument);

    // Apple arm64: six unused fixed parameters fill x2..x7 so the value reaches the stack slot.
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int FcntlDarwinArm64(int descriptor, int command, nint unused2, nint unused3,
        nint unused4, nint unused5, nint unused6, nint unused7, nint argument);

    [LibraryImport("libc", EntryPoint = "ttyname_r", SetLastError = true)]
    private static unsafe partial int TtyName(int descriptor, byte* buffer, nuint length);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true)]
    private static unsafe partial int OpenPath(byte* path, int flags);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int Close(int descriptor);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static unsafe partial int LinuxIoctl(int descriptor, nuint request, uint* value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int Descriptor;

        public short Events;

        public short Revents;
    }
}
