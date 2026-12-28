using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.RequestBody;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class ProxyErrorMappingTests
{
    private static async Task<UpstreamFailureException> FailureAsync(
        int status,
        string body,
        string message = "upstream failed",
        string? retryAfter = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (retryAfter is not null)
        {
            response.Headers.TryAddWithoutValidation("retry-after", retryAfter);
        }

        return await UpstreamFailureException.FromResponseAsync(message, response, CancellationToken.None);
    }

    [Test, Timeout(10_000)]
    public async Task ProxyErrorExceptionReturnsItsError(CancellationToken ct)
    {
        var original = new ProxyError(ProxyErrorKind.NotFound, 404, "missing", Param: "model", Code: "not_found_error");
        ProxyError? mapped = ProxyErrorMapping.Map(new ProxyErrorException(original));
        await Assert.That(mapped).IsEqualTo(original);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamFailurePreservesStatusBodyAndMessage(CancellationToken ct)
    {
        const string body = """{"error":{"message":"rate limited by upstream","type":"limit"}}""";
        UpstreamFailureException failure = await FailureAsync(429, body, retryAfter: "7");
        ProxyError? mapped = ProxyErrorMapping.Map(failure);
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.UpstreamError);
        await Assert.That(mapped.HttpStatus).IsEqualTo(429);
        await Assert.That(mapped.Message).IsEqualTo("rate limited by upstream");
        await Assert.That(mapped.RetryAfter).IsEqualTo("7");
        await Assert.That(Encoding.UTF8.GetString(mapped.UpstreamBody!)).IsEqualTo(body);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamFailureWithoutMessageUsesFailureMessage(CancellationToken ct)
    {
        UpstreamFailureException failure = await FailureAsync(500, """{"error":{}}""", "fallback failure");
        ProxyError? mapped = ProxyErrorMapping.Map(failure);
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.UpstreamError);
        await Assert.That(mapped.HttpStatus).IsEqualTo(500);
        await Assert.That(mapped.Message).IsEqualTo("fallback failure");
        await Assert.That(Encoding.UTF8.GetString(mapped.UpstreamBody!)).IsEqualTo("""{"error":{}}""");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamFailureNonStructuredTextBecomesFallbackMessage(CancellationToken ct)
    {
        UpstreamFailureException failure = await FailureAsync(502, """["array"]""", "gateway failure");
        ProxyError? mapped = ProxyErrorMapping.Map(failure);
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.UpstreamError);
        await Assert.That(mapped.HttpStatus).IsEqualTo(502);
        await Assert.That(mapped.Message).IsEqualTo("""["array"]""");
        using System.Text.Json.JsonDocument body = System.Text.Json.JsonDocument.Parse(mapped.UpstreamBody!);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("""["array"]""");
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("upstream_error");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamFailurePreservesKnownStatusWhenErrorBodyTimesOut(CancellationToken ct)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new FaultingHttpContent(_ => Task.FromException(new TimeoutException("body timeout"))),
        };
        response.Headers.TryAddWithoutValidation("retry-after", "9");

        UpstreamFailureException failure = await UpstreamFailureException.FromResponseAsync(
            "default failure",
            response,
            CancellationToken.None);
        ProxyError? mapped = ProxyErrorMapping.Map(failure);

        await Assert.That(failure.StatusCode).IsEqualTo(429);
        await Assert.That(failure.RetryAfter).IsEqualTo("9");
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.UpstreamError);
        await Assert.That(mapped.HttpStatus).IsEqualTo(429);
        await Assert.That(mapped.RetryAfter).IsEqualTo("9");
        using JsonDocument body = JsonDocument.Parse(failure.Body);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("default failure");
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("rate_limit_error");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamFailurePropagatesCallerCancellationWhileReadingErrorBody(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.Cancel();
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new FaultingHttpContent(token => Task.FromCanceled(token)),
        };
        OperationCanceledException? canceled = null;
        try
        {
            _ = await UpstreamFailureException.FromResponseAsync("default failure", response, cts.Token);
        }
        catch (OperationCanceledException exception)
        {
            canceled = exception;
        }

        await Assert.That(canceled).IsNotNull();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamFailureIgnoresUnknownCharsetAndStripsOneBom(CancellationToken ct)
    {
        const string body = """{"error":{"message":"rate limited by upstream","type":"limit"}}""";
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(body)];
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new ByteArrayContent(bytes),
        };
        response.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(
            "application/json; charset=not-a-real-charset");
        response.Headers.TryAddWithoutValidation("retry-after", "7");

        UpstreamFailureException failure = await UpstreamFailureException.FromResponseAsync(
            "upstream failed",
            response,
            CancellationToken.None);
        ProxyError? mapped = ProxyErrorMapping.Map(failure);

        await Assert.That(failure.StatusCode).IsEqualTo(429);
        await Assert.That(failure.Body).IsEqualTo(body);
        await Assert.That(mapped!.HttpStatus).IsEqualTo(429);
        await Assert.That(mapped.Message).IsEqualTo("rate limited by upstream");
        await Assert.That(mapped.RetryAfter).IsEqualTo("7");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamFailureBodyCancellationWinsOverConcurrentIOException(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Content = new FaultingHttpContent(_ =>
            {
                cts.Cancel();
                return Task.FromException(new IOException("upstream read failed"));
            }),
        };

        Exception? observed = null;
        try
        {
            _ = await UpstreamFailureException.FromResponseAsync("default failure", response, cts.Token);
        }
        catch (Exception exception)
        {
            observed = exception;
        }

        await Assert.That(observed is OperationCanceledException).IsTrue()
            .Because(observed?.GetType().FullName ?? "no exception");
        await Assert.That(ProxyErrorMapping.Map(observed!, clientAborted: true)).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed class FaultingHttpContent(Func<CancellationToken, Task> serialize) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            serialize(CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            serialize(cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Test, Timeout(10_000)]
    public async Task TimeoutExceptionMapsTo504(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new TimeoutException("slow"));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Timeout);
        await Assert.That(mapped.HttpStatus).IsEqualTo(504);
        await Assert.That(mapped.Message).IsEqualTo(ProxyErrorMapping.TimeoutMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OperationCanceledWithoutClientAbortMapsTo504(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new OperationCanceledException("upstream timeout"));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Timeout);
        await Assert.That(mapped.HttpStatus).IsEqualTo(504);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClientAbortedOperationCanceledReturnsNull(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new OperationCanceledException(), clientAborted: true);
        await Assert.That(mapped).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ClientAbortedNonCanceledExceptionStillMaps(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new InvalidOperationException("boom"), clientAborted: true);
        await Assert.That(mapped).IsNotNull();
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Internal);
        await Assert.That(mapped.HttpStatus).IsEqualTo(500);
        await Assert.That(mapped.Message).IsEqualTo(ProxyErrorMapping.InternalMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AggregateExceptionContainingTimeoutMapsTo504(CancellationToken ct)
    {
        var exception = new AggregateException(new InvalidOperationException("x"), new TimeoutException("t"));
        ProxyError? mapped = ProxyErrorMapping.Map(exception);
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Timeout);
        await Assert.That(mapped.HttpStatus).IsEqualTo(504);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task HttpRequestExceptionWrappingSocketTimeoutMapsTo504(CancellationToken ct)
    {
        var exception = new HttpRequestException("request failed", new SocketException((int)SocketError.TimedOut));
        ProxyError? mapped = ProxyErrorMapping.Map(exception);
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Timeout);
        await Assert.That(mapped.HttpStatus).IsEqualTo(504);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task IOExceptionWrappingSocketTimeoutMapsTo504(CancellationToken ct)
    {
        var exception = new IOException("read failed", new SocketException((int)SocketError.TimedOut));
        ProxyError? mapped = ProxyErrorMapping.Map(exception);
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Timeout);
        await Assert.That(mapped.HttpStatus).IsEqualTo(504);
        await Assert.That(mapped.Message).IsEqualTo(ProxyErrorMapping.TimeoutMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SocketTimeoutMapsTo504(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new SocketException((int)SocketError.TimedOut));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Timeout);
        await Assert.That(mapped.HttpStatus).IsEqualTo(504);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task HttpRequestExceptionUsesItsMessageAsInternalError(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new HttpRequestException("connection reset"));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Internal);
        await Assert.That(mapped.HttpStatus).IsEqualTo(500);
        await Assert.That(mapped.Message).IsEqualTo("connection reset");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task IOExceptionUsesItsMessageAsInternalError(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new IOException("pipe closed"));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Internal);
        await Assert.That(mapped.HttpStatus).IsEqualTo(500);
        await Assert.That(mapped.Message).IsEqualTo("pipe closed");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonTimeoutSocketExceptionUsesItsMessageAsInternalError(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new SocketException((int)SocketError.ConnectionReset));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Internal);
        await Assert.That(mapped.HttpStatus).IsEqualTo(500);
        await Assert.That(mapped.Message.Length).IsGreaterThan(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BearerUnavailableMapsToMissingToken(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new CopilotBearerUnavailableException("no token"));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Internal);
        await Assert.That(mapped.HttpStatus).IsEqualTo(500);
        await Assert.That(mapped.Message).IsEqualTo(ProxyErrorMapping.MissingTokenMessage);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BadHttpRequestMapsToInvalidRequestWithItsStatus(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new BadHttpRequestException(
            "Request body too large. The max request body size is 33554432 bytes.", 413));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.InvalidRequest);
        await Assert.That(mapped.HttpStatus).IsEqualTo(413);
        await Assert.That(mapped.Message).IsEqualTo(RequestLimits.TooLargeMessage);
        ProxyError? badRequest = ProxyErrorMapping.Map(new BadHttpRequestException("bad input", 400));
        await Assert.That(badRequest!.HttpStatus).IsEqualTo(400);
        await Assert.That(badRequest.Message).IsEqualTo("bad input");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownExceptionMapsToFixedInternalMessage(CancellationToken ct)
    {
        ProxyError? mapped = ProxyErrorMapping.Map(new InvalidOperationException("secret detail"));
        await Assert.That(mapped!.Kind).IsEqualTo(ProxyErrorKind.Internal);
        await Assert.That(mapped.HttpStatus).IsEqualTo(500);
        await Assert.That(mapped.Message).IsEqualTo(ProxyErrorMapping.InternalMessage);
        await Assert.That(mapped.Message).IsNotEqualTo("secret detail");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NullExceptionThrowsArgumentNullException(CancellationToken ct)
    {
        ArgumentNullException? caught = null;
        try
        {
            ProxyErrorMapping.Map(null!);
        }
        catch (ArgumentNullException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task IsTimeoutLikeReportsNestedAndRejectsDeepAggregates(CancellationToken ct)
    {
        await Assert.That(ProxyErrorMapping.IsTimeoutLike(new TimeoutException())).IsTrue();
        await Assert.That(ProxyErrorMapping.IsTimeoutLike(new InvalidOperationException())).IsFalse();
        await Assert.That(ProxyErrorMapping.IsTimeoutLike(
            new HttpRequestException("x", new SocketException((int)SocketError.TimedOut)))).IsTrue();
        await Assert.That(ProxyErrorMapping.IsTimeoutLike(
            new HttpRequestException("x", new InvalidOperationException()))).IsFalse();
        Exception nested = new InvalidOperationException();
        Exception timeout = new TimeoutException();
        for (int index = 0; index < 18; index++)
        {
            nested = new AggregateException(nested);
            timeout = new AggregateException(timeout);
        }

        await Assert.That(ProxyErrorMapping.IsTimeoutLike(nested)).IsFalse();
        await Assert.That(ProxyErrorMapping.IsTimeoutLike(timeout)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
