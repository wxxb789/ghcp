using System.Runtime.InteropServices;

namespace Ghcp.Platform.Unix;

internal sealed partial class UnixStandardErrorTextWriter : StandardErrorTextWriter
{
    private const int StandardErrorDescriptor = 2;
    private const int Interrupted = 4;
    private const int BrokenPipe = 32;
    private const int WriteTimeoutMilliseconds = 250;
    private const short PollOut = 0x0004;
    private const short PollError = 0x0008;
    private const short PollHangUp = 0x0010;
    private const short PollInvalid = 0x0020;

    private readonly int _descriptor;

    public UnixStandardErrorTextWriter()
        : this(StandardErrorDescriptor)
    {
    }

    internal UnixStandardErrorTextWriter(int descriptor) => _descriptor = descriptor;

    protected override void WriteChars(ReadOnlySpan<char> chars) => WriteEncoded(chars);

    protected override unsafe void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        // A terminal hands the bytes to its own line discipline, so only a redirected descriptor can
        // be a pipe whose reader stopped draining: that one is polled before every write, because a
        // write of a full pipe would block the approval queue forever.
        bool bounded = !UnixTerminal.IsTerminal(_descriptor);
        while (!bytes.IsEmpty)
        {
            if (bounded)
            {
                WaitForSpace();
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
            if (written < 0 && error == Interrupted)
            {
                continue;
            }

            // A zero-length write and every error, a broken pipe (EPIPE) included, mean the prompt
            // never reached the operator: returning quietly would wait for an answer nobody saw.
            throw new IOException(error == BrokenPipe
                ? "standard error is a closed pipe"
                : $"cannot write to standard error (errno {error})");
        }
    }

    private unsafe void WaitForSpace()
    {
        var descriptor = new PollDescriptor { Descriptor = _descriptor, Events = PollOut };
        while (true)
        {
            int ready = Poll(&descriptor, 1, WriteTimeoutMilliseconds);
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

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint Write(int descriptor, byte* buffer, nuint count);

    // nfds_t is 32-bit on macOS and 64-bit on Linux; a single descriptor is identical either way.
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static unsafe partial int Poll(PollDescriptor* descriptors, nuint count, int timeoutMilliseconds);

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        public int Descriptor;

        public short Events;

        public short Revents;
    }
}
