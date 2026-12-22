using System.Buffers;
using System.Text;

namespace Ghcp.Platform;

/// <summary>
/// A standard error writer that fails instead of dropping the prompt. <see cref="Console.Error"/>
/// and <see cref="Console.OpenStandardError"/> swallow a broken pipe on Unix, so a prompt the
/// operator never saw would still wait for an answer; this writer writes BOM-less UTF-8 straight to
/// the descriptor and surfaces an OS refusal as <see cref="IOException"/>.
/// </summary>
public abstract class StandardErrorTextWriter : TextWriter
{
    private const int StackBufferBytes = 512;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The process standard error, opened once for the approval console.</summary>
    public static StandardErrorTextWriter StandardError { get; } = Create();

    public override Encoding Encoding => Utf8;

    /// <summary>
    /// Wraps an existing descriptor so a test can prove that a write failure is surfaced instead of
    /// swallowed; the descriptor is borrowed and never closed by the returned writer.
    /// </summary>
    internal static StandardErrorTextWriter Open(nint descriptor)
    {
        if (OperatingSystem.IsWindows())
        {
            return new Windows.WindowsStandardErrorTextWriter(descriptor);
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            return new Unix.UnixStandardErrorTextWriter(checked((int)descriptor));
        }

        throw new PlatformNotSupportedException("ghcp supports Windows, Linux, and macOS only.");
    }

    public override void Write(char value) => WriteChars([value]);

    public override void Write(string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            WriteChars(value);
        }
    }

    public override void Write(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ReadOnlySpan<char> chars = buffer.AsSpan(index, count);
        if (!chars.IsEmpty)
        {
            WriteChars(chars);
        }
    }

    public override void Write(ReadOnlySpan<char> buffer)
    {
        if (!buffer.IsEmpty)
        {
            WriteChars(buffer);
        }
    }

    /// <summary>The prompt is rendered by the write itself, so there is never anything buffered.</summary>
    public override void Flush()
    {
    }

    /// <summary>Writes characters; implementations go to the OS unbuffered and throw on refusal.</summary>
    protected abstract void WriteChars(ReadOnlySpan<char> chars);

    /// <summary>Writes UTF-8 bytes; an OS refusal is an <see cref="IOException"/>, never a no-op.</summary>
    protected abstract void WriteBytes(ReadOnlySpan<byte> bytes);

    /// <summary>Encodes BOM-less UTF-8 and hands the bytes to <see cref="WriteBytes"/>.</summary>
    protected void WriteEncoded(ReadOnlySpan<char> chars)
    {
        int maximum = Utf8.GetByteCount(chars);
        if (maximum <= StackBufferBytes)
        {
            Span<byte> stack = stackalloc byte[StackBufferBytes];
            WriteBytes(stack[..Utf8.GetBytes(chars, stack)]);
            return;
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(maximum);
        try
        {
            WriteBytes(rented.AsSpan(0, Utf8.GetBytes(chars, rented)));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static StandardErrorTextWriter Create()
    {
        if (OperatingSystem.IsWindows())
        {
            return new Windows.WindowsStandardErrorTextWriter();
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            return new Unix.UnixStandardErrorTextWriter();
        }

        throw new PlatformNotSupportedException("ghcp supports Windows, Linux, and macOS only.");
    }
}
