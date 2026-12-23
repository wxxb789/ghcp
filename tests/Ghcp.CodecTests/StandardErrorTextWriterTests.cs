using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using Ghcp.CodecTests.Platform;
using Ghcp.Features.RequestGuard;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Win32.SafeHandles;

namespace Ghcp.CodecTests;

/// <summary>
/// The approval prompt must reach standard error or refuse the request: a writer that silently drops
/// a broken pipe would leave an unanswerable prompt holding the queue.
/// </summary>
public sealed class StandardErrorTextWriterTests
{
    [Test, Timeout(10_000)]
    public async Task WriteReachesTheDescriptorAsBomLessUtf8(CancellationToken ct)
    {
        string path = TempPath();
        byte[] expected = Encoding.UTF8.GetBytes("Accept incoming request? \u4f60\u597d");
        try
        {
            using (SafeFileHandle descriptor = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write))
            using (TextWriter writer = StandardErrorTextWriter.Open(descriptor.DangerousGetHandle()))
            {
                writer.Write("Accept incoming request? \u4f60\u597d");
            }

            byte[] written = await File.ReadAllBytesAsync(path, ct);
            // A byte order mark would corrupt the first prompt the operator sees.
            await Assert.That(written.SequenceEqual(expected)).IsTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UnwritableDescriptorFailsInsteadOfDroppingThePrompt(CancellationToken ct)
    {
        string path = TempPath();
        try
        {
            await File.WriteAllBytesAsync(path, [1, 2, 3], ct);
            // A read-only descriptor rejects the write at the OS, the same way a broken pipe does.
            using SafeFileHandle descriptor = File.OpenHandle(path, FileMode.Open, FileAccess.Read);
            using TextWriter writer = StandardErrorTextWriter.Open(descriptor.DangerousGetHandle());

            await Assert.That(() => writer.Write("Accept incoming request?")).Throws<IOException>();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UnwritableStandardErrorRejectsEvenWithAQueuedYes(CancellationToken ct)
    {
        string path = TempPath();
        var keys = new ConcurrentQueue<ConsoleKeyInfo>();
        try
        {
            await File.WriteAllBytesAsync(path, [0], ct);
            using SafeFileHandle descriptor = File.OpenHandle(path, FileMode.Open, FileAccess.Read);
            // The answer arrives only after the prompt was attempted: a request refused for an
            // unrendered prompt must never consume it.
            using var output = new PromptAttemptWriter(
                StandardErrorTextWriter.Open(descriptor.DangerousGetHandle()),
                () => keys.Enqueue(new ConsoleKeyInfo('y', ConsoleKey.Y, shift: false, alt: false, control: false)));
            var console = new BclApprovalConsole(
                new FakeTimeProvider(),
                () => false,
                () => false,
                _ => { },
                () => !keys.IsEmpty,
                () => keys.TryDequeue(out ConsoleKeyInfo key) ? key : throw new InvalidOperationException("No key available."),
                output,
                stdinIsBackground: () => false);
            var gate = new ManualApprovalGate(console);

            var failure = await Assert.ThrowsAsync<ProxyErrorException>(() => gate.AcquireAsync(ct).AsTask());

            await Assert.That(failure!.Error.Kind).IsEqualTo(ProxyErrorKind.ApprovalRejected);
            await Assert.That(output.Attempts).IsGreaterThan(0);
            // The prompt that failed to render was refused before any decision was read: the key
            // queued behind it never approved this request.
            await Assert.That(failure.Error.HttpStatus).IsEqualTo(403);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test, Timeout(10_000)]
    public async Task NulDeviceAcceptsThePromptThroughTheByteStreamPath(CancellationToken ct)
    {
        if (!StandardErrorProbe.IsWindows)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }

        using SafeFileHandle descriptor = StandardErrorProbe.OpenNul();
        using TextWriter writer = StandardErrorTextWriter.Open(descriptor.DangerousGetHandle());

        // NUL is a character device without a console mode: taking it for a console would hand a
        // byte stream to WriteConsoleW and fail the prompt that the operator never needed to see.
        writer.Write("Accept incoming request?");
        writer.Flush();
        await Assert.That(descriptor.IsInvalid).IsFalse();
    }

    [Test, Timeout(10_000)]
    [Arguments(0L)]
    [Arguments(-1L)]
    public async Task MissingStandardErrorHandleFailsInsteadOfHanging(long handle, CancellationToken ct)
    {
        if (!StandardErrorProbe.IsWindows)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }

        using TextWriter writer = StandardErrorTextWriter.Open((nint)handle);

        await Assert.That(() => writer.Write("Accept incoming request?")).Throws<IOException>();
    }

    [Test, Timeout(10_000)]
    public async Task ConsolePathNamesTheWriteConsoleWEntryPoint(CancellationToken ct)
    {
        if (!StandardErrorProbe.IsWindows)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }

        // ExactSpelling probes the exact symbol, and kernel32 exports WriteConsoleW but no
        // WriteConsole: a console write that names the bare symbol could never resolve.
        await Assert.That(StandardErrorProbe.HasWriteConsoleW()).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ConsolePathWritesThroughWriteConsoleW(CancellationToken ct)
    {
        if (!StandardErrorProbe.IsWindows)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }

        using SafeFileHandle buffer = StandardErrorProbe.OpenConsoleScreenBuffer();
        if (buffer.IsInvalid)
        {
            // A test host without a console cannot create one; the export probe above still covers
            // the entry point name, and every host that has a console exercises the real call.
            ct.ThrowIfCancellationRequested();
            return;
        }

        using TextWriter writer = StandardErrorTextWriter.Open(buffer.DangerousGetHandle());

        // A console handle takes UTF-16 through WriteConsoleW: an EntryPoint that named the missing
        // WriteConsole export would throw here instead of only failing a symbol probe.
        writer.Write("Accept incoming request?");
        await Assert.That(buffer.IsInvalid).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FullPipeFailsClosedAndCancelsItsBlockedWrite(CancellationToken ct)
    {
        if (!StandardErrorProbe.IsWindows)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }

        using var read = new AnonymousPipeServerStream(PipeDirection.In);
        await using var write = new AnonymousPipeClientStream(PipeDirection.Out, read.ClientSafePipeHandle);
        using TextWriter writer = StandardErrorTextWriter.Open(write.SafePipeHandle.DangerousGetHandle());

        // Nobody drains the read end, so the pipe fills and a plain WriteFile would block forever. The
        // prompt must be refused instead of holding the approval queue for a reader that is gone.
        await Assert.That(() => writer.Write(new string('x', 64 * 1024))).Throws<IOException>();

        // The write end stays open: a sentinel that arrives alone proves the blocked write was
        // cancelled rather than abandoned (nothing of the rejected prompt follows the refusal) and
        // that the refusal left the pipe usable.
        byte[] sentinel = "OK"u8.ToArray();
        await write.WriteAsync(sentinel, ct);
        await write.DisposeAsync();

        byte[] drained = new byte[8192];
        long received = 0;
        int count;
        while ((count = await read.ReadAsync(drained, ct)) > 0)
        {
            received += count;
        }

        await Assert.That(received).IsEqualTo(sentinel.Length);
        await Assert.That(drained.AsSpan(0, sentinel.Length).SequenceEqual(sentinel)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task FullUnixPipeFailsClosedAndRestoresTheDescriptorFlags(CancellationToken ct)
    {
        if (StandardErrorProbe.IsWindows)
        {
            ct.ThrowIfCancellationRequested();
            return;
        }

        using var read = new AnonymousPipeServerStream(PipeDirection.In);
        nint descriptor = read.ClientSafePipeHandle.DangerousGetHandle();
        using TextWriter writer = StandardErrorTextWriter.Open(descriptor);

        // A fresh pipe descriptor is blocking, and the writer must leave it exactly as it found it.
        await Assert.That(StandardErrorProbe.IsNonBlocking(descriptor)).IsFalse();

        // Nobody drains the read end, and the prompt is far larger than any pipe buffer: the
        // descriptor has to be made non-blocking for the bounded poll to be the only thing standing
        // between a full pipe and a blocked approval queue.
        using var started = new ManualResetEventSlim();
        Task write = Task.Run(async () =>
        {
            started.Set();
            await Assert.That(() => writer.Write(new string('x', 256 * 1024))).Throws<IOException>();
        }, ct);

        started.Wait(ct);
        bool toggled = false;
        using var spinner = new ManualResetEventSlim();
        while (!write.IsCompleted)
        {
            if (StandardErrorProbe.IsNonBlocking(descriptor))
            {
                toggled = true;
                break;
            }

            spinner.Wait(5, ct);
        }

        await write.WaitAsync(ct);
        await Assert.That(toggled).IsTrue();
        await Assert.That(StandardErrorProbe.IsNonBlocking(descriptor)).IsFalse();
    }

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), "ghcp-standard-error-" + Guid.NewGuid().ToString("N") + ".txt");

    private sealed class PromptAttemptWriter(TextWriter inner, Action onAttempt) : TextWriter
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value)
        {
            Attempt();
            inner.Write(value);
        }

        public override void Write(string? value)
        {
            Attempt();
            inner.Write(value);
        }

        public override void Write(ReadOnlySpan<char> buffer)
        {
            Attempt();
            inner.Write(buffer);
        }

        private void Attempt()
        {
            Interlocked.Increment(ref _attempts);
            onAttempt();
        }
    }
}
