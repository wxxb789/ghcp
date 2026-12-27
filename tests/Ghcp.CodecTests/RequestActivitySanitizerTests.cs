using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class RequestActivitySanitizerTests
{
    [Test]
    public async Task KnownEndpointsAreClassified(CancellationToken ct)
    {
        string[] paths =
        [
            "/", "/health", "/token", "/usage", "/models", "/v1/models", "/embeddings", "/v1/embeddings",
            "/images/generations", "/v1/images/generations", "/images/edits", "/v1/images/edits",
            "/decisions", "/v1/decisions", "/systemone", "/v1/systemone",
            "/chat/completions", "/v1/chat/completions", "/responses", "/v1/responses",
            "/responses/input_tokens", "/v1/responses/input_tokens", "/v1/messages", "/v1/messages/count_tokens",
        ];
        foreach (string path in paths)
        {
            await Assert.That(RequestEndpointClassifier.Classify("http://localhost" + path)).IsEqualTo(path).Because(path);
        }
    }

    [Test]
    public async Task TrailingSlashNormalizedOnceAndUnknownIsUnmatched(CancellationToken ct)
    {
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/v1/messages/")).IsEqualTo("/v1/messages");
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/v1/messages//")).IsEqualTo("unmatched");
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/unknown/path")).IsEqualTo("unmatched");
    }

    [Test]
    public async Task DynamicResponseEndpointsNormalized(CancellationToken ct)
    {
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/responses/resp_123"))
            .IsEqualTo("/responses/:responseId");
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/v1/responses/resp_123/input_items"))
            .IsEqualTo("/v1/responses/:responseId/input_items");
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/responses/resp_123/other"))
            .IsEqualTo("unmatched");
    }

    [Test]
    public async Task DashboardPathsAreExcluded(CancellationToken ct)
    {
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/dashboard")).IsNull();
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/dashboard/api/overview")).IsNull();
        await Assert.That(RequestEndpointClassifier.Classify("http://localhost/dashboard/anything")).IsNull();
    }

    [Test]
    public async Task MalformedUrlIsUnmatched(CancellationToken ct)
    {
        await Assert.That(RequestEndpointClassifier.Classify("not a url")).IsEqualTo("unmatched");
        await Assert.That(RequestEndpointClassifier.Classify("")).IsEqualTo("unmatched");
        await Assert.That(RequestEndpointClassifier.Classify(null)).IsEqualTo("unmatched");
    }

    [Test]
    public async Task MethodAllowlistAcceptsUppercaseShortAndRejectsOthers(CancellationToken ct)
    {
        await Assert.That(RequestErrorSanitizer.SanitizeMethod("POST")).IsEqualTo("POST");
        await Assert.That(RequestErrorSanitizer.SanitizeMethod("ABCDEFGHIJKL")).IsEqualTo("ABCDEFGHIJKL");
        await Assert.That(RequestErrorSanitizer.SanitizeMethod("ABCDEFGHIJKLM")).IsEqualTo("OTHER");
        await Assert.That(RequestErrorSanitizer.SanitizeMethod("post")).IsEqualTo("OTHER");
        await Assert.That(RequestErrorSanitizer.SanitizeMethod("P0ST")).IsEqualTo("OTHER");
        await Assert.That(RequestErrorSanitizer.SanitizeMethod(null)).IsEqualTo("OTHER");
    }

    [Test]
    public async Task ModelIdAllowlistRejectsUnsafeAndOverlongValues(CancellationToken ct)
    {
        await Assert.That(RequestErrorSanitizer.SanitizeModelId("claude-sonnet-4.5")).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(RequestErrorSanitizer.SanitizeModelId("gpt/5:beta_1.2-3")).IsEqualTo("gpt/5:beta_1.2-3");
        await Assert.That(RequestErrorSanitizer.SanitizeModelId("-leading")).IsEqualTo("invalid-model-id");
        await Assert.That(RequestErrorSanitizer.SanitizeModelId("has space")).IsEqualTo("invalid-model-id");
        await Assert.That(RequestErrorSanitizer.SanitizeModelId("has\nnewline")).IsEqualTo("invalid-model-id");
        await Assert.That(RequestErrorSanitizer.SanitizeModelId(new string('a', 128))).IsEqualTo(new string('a', 128));
        await Assert.That(RequestErrorSanitizer.SanitizeModelId(new string('a', 129))).IsEqualTo("invalid-model-id");
    }

    [Test]
    public async Task TagAllowlistRejectsUnsafeAndOverlongValues(CancellationToken ct)
    {
        await Assert.That(RequestErrorSanitizer.SanitizeTag("account_1.a-b:c")).IsEqualTo("account_1.a-b:c");
        await Assert.That(RequestErrorSanitizer.SanitizeTag("bad slash/path")).IsEqualTo("unknown");
        await Assert.That(RequestErrorSanitizer.SanitizeTag("bad@tag")).IsEqualTo("unknown");
        await Assert.That(RequestErrorSanitizer.SanitizeTag(new string('a', 64))).IsEqualTo(new string('a', 64));
        await Assert.That(RequestErrorSanitizer.SanitizeTag(new string('a', 65))).IsEqualTo("unknown");
        await Assert.That(RequestErrorSanitizer.SanitizeTag(null)).IsEqualTo("unknown");
    }

    [Test]
    public async Task AcceptedErrorSummariesRoundTrip(CancellationToken ct)
    {
        string[] allowed =
        [
            "Unhandled proxy error", "Upstream timeout", "Request validation failed", "Unknown endpoint",
            "HTTP 400", "HTTP 429 (rate_limit_error)", "Upstream HTTP 200 (response_failed)",
            "Upstream HTTP 200 (response_stream_eof)", "HTTP 529 (overloaded_error)",
        ];
        foreach (string summary in allowed)
        {
            await Assert.That(RequestErrorSanitizer.SanitizeStoredErrorSummary(summary)).IsEqualTo(summary).Because(summary);
        }
    }

    [Test]
    public async Task ErrorSummaryUnknownCollapsesToUnhandled(CancellationToken ct)
    {
        await Assert.That(RequestErrorSanitizer.SanitizeStoredErrorSummary("raw secret message"))
            .IsEqualTo("Unhandled proxy error");
        await Assert.That(RequestErrorSanitizer.SanitizeStoredErrorSummary("HTTP 600")).IsEqualTo("Unhandled proxy error");
        await Assert.That(RequestErrorSanitizer.SanitizeStoredErrorSummary("HTTP 429 (secret value)")).IsEqualTo("Unhandled proxy error");
        await Assert.That(RequestErrorSanitizer.SanitizeStoredErrorSummary(null)).IsEqualTo("Unhandled proxy error");
    }

    [Test]
    public async Task TimeoutAnd504SanitizeToUpstreamTimeout(CancellationToken ct)
    {
        var timeout = new ProxyErrorException(new ProxyError(ProxyErrorKind.Timeout, 504, "secret timeout detail"));
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(timeout, "VALIDATION", 400)).IsEqualTo("Upstream timeout");
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(null, "ANY", 504)).IsEqualTo("Upstream timeout");
    }

    [Test]
    public async Task NotFoundValidationAndParseCodesMapToFixedSummaries(CancellationToken ct)
    {
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(null, "NOT_FOUND", 404)).IsEqualTo("Unknown endpoint");
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(null, "VALIDATION", 400)).IsEqualTo("Request validation failed");
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(null, "PARSE", 400)).IsEqualTo("Request validation failed");
    }

    [Test]
    public async Task HttpAnd4xxKeepSafeCategoryOnly(CancellationToken ct)
    {
        var rateLimit = new ProxyErrorException(new ProxyError(ProxyErrorKind.UpstreamError, 429, "raw", Code: "rate_limit_error"));
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(rateLimit, "HTTP", 429))
            .IsEqualTo("HTTP 429 (rate_limit_error)");
        var unsafeCategory = new ProxyErrorException(new ProxyError(ProxyErrorKind.InvalidRequest, 400, "raw", Code: "secret_code"));
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(unsafeCategory, "HTTP", 400))
            .IsEqualTo("HTTP 400 (invalid_request_error)");
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(null, "HTTP", 404)).IsEqualTo("HTTP 404");
    }

    [Test]
    public async Task FiveXxUnknownAndUnsafeCategoryCollapseToUnhandled(CancellationToken ct)
    {
        var unknown = new ProxyErrorException(new ProxyError(ProxyErrorKind.Internal, 500, "raw secret"));
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(unknown, "UNKNOWN", 500))
            .IsEqualTo("Unhandled proxy error");
        var unsafeCategory = new ProxyErrorException(new ProxyError(ProxyErrorKind.UpstreamError, 502, "raw", Code: "secret_code"));
        await Assert.That(RequestErrorSanitizer.SanitizeObservedError(unsafeCategory, "UNKNOWN", 502))
            .IsEqualTo("Unhandled proxy error");
        await Assert.That(RequestErrorSanitizer.IsErrorCategory("rate_limit_error")).IsTrue();
        await Assert.That(RequestErrorSanitizer.IsErrorCategory("secret_code")).IsFalse();
    }
}
