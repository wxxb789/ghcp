using System.Runtime.InteropServices;

namespace Ghcp.Platform.Unix;

internal sealed partial class UnixStandardErrorTextWriter : StandardErrorTextWriter
{
    private const int StandardErrorDescriptor = 2;
    private const int Interrupted = 4;
    private const int BrokenPipe = 32;

    private readonly int _descriptor;

    public UnixStandardErrorTextWriter()
        : this(StandardErrorDescriptor)
    {
    }

    internal UnixStandardErrorTextWriter(int descriptor) => _descriptor = descriptor;

    protected override void WriteChars(ReadOnlySpan<char> chars) => WriteEncoded(chars);

    protected override unsafe void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        // A terminal takes UTF-8 bytes as they are; no console stream sits in between to drop the
        // error the way Console.OpenStandardError does.
        while (!bytes.IsEmpty)
        {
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

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint Write(int descriptor, byte* buffer, nuint count);
}
