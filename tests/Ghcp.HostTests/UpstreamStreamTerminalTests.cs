using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Kernel.Wire;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

/// <summary>
/// How a stream ends: a deadline that cancels the read records an upstream failure, while a clean
/// end of stream is never retroactively reclassified by a token that fires afterwards.
/// </summary>
public sealed class UpstreamStreamTerminalTests
{
    [Test, Timeout(10_000)]
    [Arguments(ChatPath, ClientProtocol.OpenAiChat)]
    [Arguments(MessagesPath, ClientProtocol.AnthropicMessages)]
    [Arguments(ResponsesPath, ClientProtocol.OpenAiResponses)]
    public async Task DeadlineCancelsAReadStalledAfterTheLastFrameAndRecordsTheFailure(
        string route, ClientProtocol protocol, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var upstream = new StallingUpstreamStream();
        string wire = WirePath(route);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) => request.RequestUri?.AbsolutePath == wire
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(upstream) })
                    : invoker.SendAsync(request, token));
            });
        upstream.Frame = Encoding.UTF8.GetBytes(await FirstFrameAsync(app, route, ct));

        var writer = new TerminalDirectWriter();
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(BodyFor(route, ",\"stream\":true")));
        context.Features.Set<IHttpResponseBodyFeature>(new FlowControlledBodyFeature(writer));
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        Task<PatchOutcome?> pending = runner.ExecuteAsync(context, protocol, ct);
        await writer.FirstFlush.WaitAsync(ct);

        // The upstream did not end: the deadline cancels the wait for the next frame, which is an
        // upstream failure rather than a clean end of stream.
        clock.Advance(TimeSpan.FromSeconds(3));

        PatchOutcome outcome = await pending.WaitAsync(ct)
            ?? throw new InvalidOperationException("the stalled stream did not produce an outcome.");
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsTrue();
        await Assert.That(upstream.Canceled.IsCompleted).IsTrue();
        await Assert.That(upstream.CanRead).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedMessagesDeadlineCancelsAReadStalledAfterTheFirstFrame(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var upstream = new StallingUpstreamStream();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) => request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(upstream) })
                    : invoker.SendAsync(request, token));
            });
        upstream.Frame = Encoding.UTF8.GetBytes(
            "data: {\"id\":\"c\",\"model\":\"served\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"}}]}\n\n");

        var writer = new TerminalDirectWriter();
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(
            Messages(TranslatedMessagesSource, ",\"stream\":true")));
        context.Features.Set<IHttpResponseBodyFeature>(new FlowControlledBodyFeature(writer));
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        Task<PatchOutcome?> pending = runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, ct);
        await writer.FirstFlush.WaitAsync(ct);

        clock.Advance(TimeSpan.FromSeconds(3));

        PatchOutcome outcome = await pending.WaitAsync(ct)
            ?? throw new InvalidOperationException("the stalled translated stream did not produce an outcome.");
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsTrue();
        await Assert.That(upstream.Canceled.IsCompleted).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath, ClientProtocol.OpenAiChat)]
    [Arguments(MessagesPath, ClientProtocol.AnthropicMessages)]
    [Arguments(ResponsesPath, ClientProtocol.OpenAiResponses)]
    public async Task CleanEofEndsTheStreamEvenWhenTheDeadlineFiresJustAfterwards(
        string route, ClientProtocol protocol, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        string wire = WirePath(route);
        byte[][] body = new byte[1][];
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) => request.RequestUri?.AbsolutePath == wire
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body[0]) })
                    : invoker.SendAsync(request, token));
            });
        body[0] = Encoding.UTF8.GetBytes(await FirstFrameAsync(app, route, ct));

        var writer = new TerminalDirectWriter();
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(BodyFor(route, ",\"stream\":true")));
        context.Features.Set<IHttpResponseBodyFeature>(new FlowControlledBodyFeature(writer));
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        PatchOutcome outcome = await runner.ExecuteAsync(context, protocol, ct).WaitAsync(ct)
            ?? throw new InvalidOperationException("the finished stream did not produce an outcome.");
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsFalse();

        // The response already ended cleanly: a deadline firing afterwards never retroactively
        // turns the delivered frames into an upstream failure.
        clock.Advance(TimeSpan.FromSeconds(3));
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TranslatedMessagesCleanEofIgnoresALaterDeadline(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        byte[][] body = new byte[1][];
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            upstreamTimeoutSeconds: 3, upstreamQueueConcurrency: 1, wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) => request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body[0]) })
                    : invoker.SendAsync(request, token));
            });
        body[0] = Encoding.UTF8.GetBytes(
            "data: {\"id\":\"c\",\"model\":\"served\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}\n\n"
            + "data: [DONE]\n\n");

        var writer = new TerminalDirectWriter();
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(
            Messages(TranslatedMessagesSource, ",\"stream\":true")));
        context.Features.Set<IHttpResponseBodyFeature>(new FlowControlledBodyFeature(writer));
        GenerativePipelineRunner runner = app.Services.GetRequiredService<GenerativePipelineRunner>();
        PatchOutcome outcome = await runner.ExecuteAsync(context, ClientProtocol.AnthropicMessages, ct).WaitAsync(ct)
            ?? throw new InvalidOperationException("the finished translated stream did not produce an outcome.");
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsFalse();

        clock.Advance(TimeSpan.FromSeconds(3));
        await Assert.That(outcome.Effects.Contains("stream_upstream_failed")).IsFalse();
    }

    /// <summary>Serves one frame and then keeps the connection open until the deadline cancels it.</summary>
    private sealed class StallingUpstreamStream : Stream
    {
        private readonly TaskCompletionSource _canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _delivered;
        private bool _disposed;

        public byte[] Frame { get; set; } = [];

        public Task Canceled => _canceled.Task;

        public override bool CanRead => !_disposed;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _delivered, 1) == 0)
            {
                int count = Math.Min(buffer.Length, Frame.Length);
                Frame.AsSpan(0, count).CopyTo(buffer.Span);
                return count;
            }

            using CancellationTokenRegistration registration = cancellationToken.UnsafeRegister(
                static state => ((TaskCompletionSource)state!).TrySetResult(), _canceled);
            await _canceled.Task;
            cancellationToken.ThrowIfCancellationRequested();
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>A downstream writer whose every flush drains immediately.</summary>
    private sealed class TerminalDirectWriter : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private readonly TaskCompletionSource _firstFlush = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstFlush => _firstFlush.Task;

        public override void Advance(int bytes) => _buffer.Advance(bytes);

        public override Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);

        public override Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);

        public override void CancelPendingFlush()
        {
        }

        public override void Complete(Exception? exception = null)
        {
        }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            _firstFlush.TrySetResult();
            return ValueTask.FromResult(new FlushResult(isCanceled: false, isCompleted: false));
        }
    }

    private sealed class FlowControlledBodyFeature(PipeWriter writer) : StreamResponseBodyFeature(Stream.Null), IHttpResponseBodyFeature
    {
        PipeWriter IHttpResponseBodyFeature.Writer => writer;
    }
}
