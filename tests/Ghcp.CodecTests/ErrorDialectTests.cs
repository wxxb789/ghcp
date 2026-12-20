using System.Text;
using System.Text.Json;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

public sealed class ErrorDialectTests
{
    public static IEnumerable<(string Label, ProxyErrorKind Kind, int Status, string ExpectedType)> KindCases()
    {
        yield return ("invalid-404", ProxyErrorKind.InvalidRequest, 404, "not_found_error");
        yield return ("invalid-400", ProxyErrorKind.InvalidRequest, 400, "invalid_request_error");
        yield return ("local-refusal", ProxyErrorKind.LocalRefusal, 400, "invalid_request_error");
        yield return ("misdirected-host", ProxyErrorKind.MisdirectedHost, 400, "invalid_request_error");
        yield return ("not-found", ProxyErrorKind.NotFound, 404, "not_found_error");
        yield return ("queue-full", ProxyErrorKind.QueueFull, 429, "overloaded_error");
        yield return ("timeout", ProxyErrorKind.Timeout, 504, "timeout_error");
        yield return ("translation-failure-request", ProxyErrorKind.TranslationFailure, 400, "translation_error");
        yield return ("translation-failure-response", ProxyErrorKind.TranslationFailure, 502, "error");
        yield return ("upstream-429", ProxyErrorKind.UpstreamError, 429, "rate_limit_error");
        yield return ("upstream-529", ProxyErrorKind.UpstreamError, 529, "overloaded_error");
        yield return ("upstream-other", ProxyErrorKind.UpstreamError, 500, "upstream_error");
        yield return ("internal", ProxyErrorKind.Internal, 500, "error");
    }

    public static IEnumerable<(string Label, string Path, ErrorDialectKind Expected)> PathCases()
    {
        yield return ("messages", "/v1/messages", ErrorDialectKind.Anthropic);
        yield return ("messages-trailing", "/v1/messages/", ErrorDialectKind.Anthropic);
        yield return ("count-tokens", "/v1/messages/count_tokens", ErrorDialectKind.Anthropic);
        yield return ("count-tokens-trailing", "/v1/messages/count_tokens/", ErrorDialectKind.Anthropic);
        yield return ("chat", "/v1/chat/completions", ErrorDialectKind.OpenAi);
        yield return ("responses", "/v1/responses", ErrorDialectKind.OpenAi);
        yield return ("models", "/v1/models", ErrorDialectKind.OpenAi);
        yield return ("root", "/", ErrorDialectKind.OpenAi);
        yield return ("empty", "", ErrorDialectKind.OpenAi);
        yield return ("prefix-only", "/v1/messages-x", ErrorDialectKind.OpenAi);
        yield return ("case-sensitive", "/V1/MESSAGES", ErrorDialectKind.OpenAi);
    }

    [Test, MethodDataSource(nameof(KindCases)), Timeout(10_000)]
    public async Task EveryKindEncodesInBothDialects(
        string label,
        ProxyErrorKind kind,
        int status,
        string expectedType,
        CancellationToken ct)
    {
        var error = new ProxyError(
            kind,
            status,
            "the message",
            Param: "field",
            Code: "the_code",
            Details: [new ProxyErrorDetail(["messages", 0, "role"], "bad role", "invalid_value", "string")]);
        await Assert.That(ProxyErrorBody.TypeFor(error)).IsEqualTo(expectedType).Because(label);

        using JsonDocument openAi = JsonDocument.Parse(OpenAiErrorEncoder.Encode(error));
        JsonElement openAiRoot = openAi.RootElement;
        await Assert.That(openAiRoot.ValueKind).IsEqualTo(JsonValueKind.Object).Because(label);
        await Assert.That(openAiRoot.TryGetProperty("type", out _)).IsFalse().Because(label);
        JsonElement openAiError = openAiRoot.GetProperty("error");
        await Assert.That(openAiError.GetProperty("message").GetString()).IsEqualTo("the message").Because(label);
        await Assert.That(openAiError.GetProperty("type").GetString()).IsEqualTo(expectedType).Because(label);
        await Assert.That(openAiError.GetProperty("param").GetString()).IsEqualTo("field").Because(label);
        await Assert.That(openAiError.GetProperty("code").GetString()).IsEqualTo("the_code").Because(label);
        JsonElement detail = openAiError.GetProperty("details")[0];
        await Assert.That(detail.GetProperty("path").GetRawText()).IsEqualTo("""["messages",0,"role"]""").Because(label);
        await Assert.That(detail.GetProperty("code").GetString()).IsEqualTo("invalid_value").Because(label);
        await Assert.That(detail.GetProperty("expected").GetString()).IsEqualTo("string").Because(label);

        using JsonDocument anthropic = JsonDocument.Parse(AnthropicErrorEncoder.Encode(error));
        JsonElement anthropicRoot = anthropic.RootElement;
        await Assert.That(anthropicRoot.GetProperty("type").GetString()).IsEqualTo("error").Because(label);
        JsonElement anthropicError = anthropicRoot.GetProperty("error");
        await Assert.That(anthropicError.GetProperty("message").GetString()).IsEqualTo("the message").Because(label);
        await Assert.That(anthropicError.GetProperty("type").GetString()).IsEqualTo(expectedType).Because(label);
        await Assert.That(anthropicError.GetProperty("param").GetString()).IsEqualTo("field").Because(label);
        await Assert.That(anthropicError.GetProperty("code").GetString()).IsEqualTo("the_code").Because(label);
        await Assert.That(anthropicError.GetProperty("details").GetArrayLength()).IsEqualTo(1).Because(label);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, MethodDataSource(nameof(PathCases)), Timeout(10_000)]
    public async Task DialectForPathMatchesRule(string label, string path, ErrorDialectKind expected, CancellationToken ct)
    {
        await Assert.That(ErrorDialect.ForPath(new PathString(path))).IsEqualTo(expected).Because(label);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LocalErrorTypeBoundaries(CancellationToken ct)
    {
        await Assert.That(ProxyErrorBody.LocalErrorType(399)).IsEqualTo("error");
        await Assert.That(ProxyErrorBody.LocalErrorType(400)).IsEqualTo("invalid_request_error");
        await Assert.That(ProxyErrorBody.LocalErrorType(404)).IsEqualTo("not_found_error");
        await Assert.That(ProxyErrorBody.LocalErrorType(499)).IsEqualTo("invalid_request_error");
        await Assert.That(ProxyErrorBody.LocalErrorType(500)).IsEqualTo("error");
        await Assert.That(ProxyErrorBody.LocalErrorType(503)).IsEqualTo("error");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TranslationFailureResponseOmitsCodeAndParam(CancellationToken ct)
    {
        var error = new ProxyError(ProxyErrorKind.TranslationFailure, 502, "Invalid upstream tool arguments for tool \"x\"");
        using JsonDocument encoded = JsonDocument.Parse(AnthropicErrorEncoder.Encode(error));
        JsonElement payload = encoded.RootElement.GetProperty("error");
        await Assert.That(payload.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(payload.GetProperty("message").GetString()).IsEqualTo("Invalid upstream tool arguments for tool \"x\"");
        await Assert.That(payload.TryGetProperty("code", out _)).IsFalse();
        await Assert.That(payload.TryGetProperty("param", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OpenAIEncoderPassesUpstreamBodyThroughVerbatim(CancellationToken ct)
    {
        byte[] upstream = Encoding.UTF8.GetBytes("""{"error":{"message":"raw","type":"rate_limit_error"}}""");
        var error = new ProxyError(ProxyErrorKind.UpstreamError, 429, "ignored", UpstreamBody: upstream);
        byte[] encoded = OpenAiErrorEncoder.Encode(error);
        await Assert.That(encoded.SequenceEqual(upstream)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AnthropicEncoderPassesTypedUpstreamBodyThroughVerbatim(CancellationToken ct)
    {
        byte[] upstream = Encoding.UTF8.GetBytes("""{"type":"error","error":{"type":"overloaded_error","message":"busy"}}""");
        var error = new ProxyError(ProxyErrorKind.UpstreamError, 529, "ignored", UpstreamBody: upstream);
        byte[] encoded = AnthropicErrorEncoder.Encode(error);
        await Assert.That(encoded.SequenceEqual(upstream)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AnthropicEncoderAddsErrorTypeToUntypedUpstreamObject(CancellationToken ct)
    {
        byte[] upstream = Encoding.UTF8.GetBytes("""{"error":{"message":"busy","type":"rate_limit_error"}}""");
        var error = new ProxyError(ProxyErrorKind.UpstreamError, 429, "ignored", UpstreamBody: upstream);
        using JsonDocument encoded = JsonDocument.Parse(AnthropicErrorEncoder.Encode(error));
        await Assert.That(encoded.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(encoded.RootElement.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("busy");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AnthropicEncoderFallsBackToEnvelopeForInvalidUpstreamBody(CancellationToken ct)
    {
        byte[] upstream = Encoding.UTF8.GetBytes("not json");
        var error = new ProxyError(
            ProxyErrorKind.UpstreamError,
            500,
            "upstream broke",
            Code: "upstream_code",
            UpstreamBody: upstream);
        using JsonDocument encoded = JsonDocument.Parse(AnthropicErrorEncoder.Encode(error));
        await Assert.That(encoded.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(encoded.RootElement.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("upstream broke");
        await Assert.That(encoded.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("upstream_error");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EncodersOmitAbsentOptionalFields(CancellationToken ct)
    {
        var error = new ProxyError(ProxyErrorKind.Internal, 500, "plain");
        using JsonDocument openAi = JsonDocument.Parse(OpenAiErrorEncoder.Encode(error));
        JsonElement openAiError = openAi.RootElement.GetProperty("error");
        await Assert.That(openAiError.TryGetProperty("param", out _)).IsFalse();
        await Assert.That(openAiError.TryGetProperty("code", out _)).IsFalse();
        await Assert.That(openAiError.TryGetProperty("details", out _)).IsFalse();
        using JsonDocument anthropic = JsonDocument.Parse(AnthropicErrorEncoder.Encode(error));
        JsonElement anthropicError = anthropic.RootElement.GetProperty("error");
        await Assert.That(anthropicError.TryGetProperty("param", out _)).IsFalse();
        await Assert.That(anthropicError.TryGetProperty("code", out _)).IsFalse();
        await Assert.That(anthropicError.TryGetProperty("details", out _)).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
