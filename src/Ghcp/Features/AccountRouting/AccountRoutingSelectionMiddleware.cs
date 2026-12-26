using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Kernel.ErrorDialect;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// Hostname account selection (ghc-proxy <c>accountRoutingWrapper</c>, <c>src/server.ts:30-41,243</c>).
/// Runs first in the pipeline: resolves the request authority host to a runtime, binds it for the
/// request lifetime, and rejects an unknown hostname with 421 before any route, guard, body read or
/// upstream dispatch. Forwarded host headers are never consulted.
/// </summary>
public sealed class AccountRoutingSelectionMiddleware
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task InvokeAsync(
        HttpContext context,
        RequestDelegate next,
        AccountRuntimeTable table,
        AccountRuntimeAccessor accessor)
    {
        string rawHost = context.Request.Host.Host;
        string hostname = WhatwgHostname.Canonicalize(rawHost);
        AccountRuntime? runtime = table.Resolve(hostname);
        if (runtime is null)
        {
            await WriteRefusalAsync(context, hostname);
            return;
        }

        context.Features.Set(new AccountRuntimeFeature(runtime));
        using IDisposable scope = accessor.Bind(runtime);
        await next(context);
    }

    private static async Task WriteRefusalAsync(HttpContext context, string hostname)
    {
        string message =
            $"No account is configured for hostname {AccountRoutingCompiler.Quote(hostname)}.";
        bool anthropic = ErrorDialect.ForPath(context.Request.Path.Value) == ErrorDialectKind.Anthropic;
        byte[] body = Encode(message, anthropic);

        context.Response.StatusCode = 421;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    private static byte[] Encode(string message, bool anthropic)
    {
        var buffer = new ArrayBufferWriter<byte>(160);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            if (anthropic)
            {
                writer.WriteString("type", "error");
            }

            writer.WriteStartObject("error");
            writer.WriteString("message", message);
            writer.WriteString("type", "invalid_request_error");
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
