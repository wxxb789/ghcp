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
    private const int NonBlockingLinux = 0x800;
    private const int NonBlockingMacOs = 0x0004;
    private const int WriteTimeoutMilliseconds = 250;
    private const short PollOut = 0x0004;
    private const short PollError = 0x0008;
    private const short PollHangUp = 0x0010;
    private const short PollInvalid = 0x0020;

    private static readonly bool OnMacOs = OperatingSystem.IsMacOS();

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
        // A terminal hands the bytes to its own line discipline, so only a redirected descriptor can
        // be a pipe whose reader stopped draining: that one is made non-blocking and polled before
        // every attempt, because a write of a full pipe would block the approval queue forever.
        if (UnixTerminal.IsTerminal(_descriptor))
        {
            WriteAll(bytes, deadline: null);
            return;
        }

        // One absolute deadline covers every poll and every retry, so a peer that keeps refilling the
        // pipe between a poll and a write bounds the total wait instead of extending it.
        long deadline = Deadline();
        int previousFlags = MakeNonBlocking();
        try
        {
            WriteAll(bytes, deadline);
        }
        finally
        {
            RestoreFlags(previousFlags);
        }
    }

    /// <summary>
    /// Writes every byte, polling for room first when a deadline bounds the wait. The descriptor is
    /// non-blocking for a redirected one, so a full pipe refuses with EAGAIN instead of blocking.
    /// </summary>
    private unsafe void WriteAll(ReadOnlySpan<byte> bytes, long? deadline)
    {
        while (!bytes.IsEmpty)
        {
            if (deadline is { } bounded)
            {
                WaitForSpace(bounded);
            }

            nint written;
            fixed (byte* buffer = bytes)
            {
                written = Write(_descriptor, buffer, (nuint)bytes.Length);
            }

            if (written > 0)
            {
                bytes = bytes[(int)written..];
                continue;
            }

            int error = Marshal.GetLastPInvokeError();
            if (written < 0 && (error == Interrupted || (error == WouldBlock && deadline is not null)))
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
        int current = Fcntl(_descriptor, GetFlags, 0);
        if (current < 0)
        {
            throw new IOException($"cannot read the standard error flags (errno {Marshal.GetLastPInvokeError()})");
        }

        int flag = OnMacOs ? NonBlockingMacOs : NonBlockingLinux;
        if ((current & flag) != 0)
        {
            // Already non-blocking: the caller owns that choice, so the flags stay untouched.
            return -1;
        }

        if (Fcntl(_descriptor, SetFlags, current | flag) < 0)
        {
            throw new IOException($"cannot make standard error non-blocking (errno {Marshal.GetLastPInvokeError()})");
        }

        return current;
    }

    private void RestoreFlags(int previousFlags)
    {
        if (previousFlags < 0 || Fcntl(_descriptor, SetFlags, previousFlags) >= 0)
        {
            return;
        }

        throw new IOException($"cannot restore the standard error flags (errno {Marshal.GetLastPInvokeError()})");
    }

    private unsafe void WaitForSpace(long deadline)
    {
        var descriptor = new PollDescriptor { Descriptor = _descriptor, Events = PollOut };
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

    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static partial int Fcntl(int descriptor, int command, int argument);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int Descriptor;

        public short Events;

        public short Revents;
    }
}
