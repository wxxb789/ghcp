using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.M365Target;
using Ghcp.Kernel.ErrorDialect;
using Target = Ghcp.Features.M365Target.M365Target;

namespace Ghcp.Features.M365TargetGate;

/// <summary>
/// Enforces the M365 target gates for the selected runtime: loopback peer, path allowlist, and a
/// single-flight reacquire before refusing an unavailable inference request. Non-M365 targets pass.
/// </summary>
public static class M365TargetGateMiddleware
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task InvokeAsync(
        HttpContext context,
        RequestDelegate next,
        AccountRuntimeAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(accessor);

        AccountRuntime runtime = accessor.Current;
        if (runtime.TargetKind != AccountTargetKind.M365)
        {
            await next(context);
            return;
        }

        string rawPath = context.Request.Path.Value ?? string.Empty;
        M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPeer(
            context.Connection.RemoteIpAddress,
            rawPath);
        if (refusal is null)
        {
            refusal = M365TargetGatePolicy.CheckPath(rawPath);
        }

        if (refusal is not null)
        {
            await WriteRefusalAsync(context, refusal);
            return;
        }

        if (M365TargetGatePolicy.IsInferencePath(rawPath))
        {
            M365TargetState? state = runtime.M365;
            if (state is { IsReady: false })
            {
                if (runtime.Bearer is Target target)
                {
                    await target.InitializeAsync(context.RequestAborted);
                }

                if (!state.IsReady)
                {
                    M365TargetGatePolicy.Refusal? unavailable = M365TargetGatePolicy.CheckAvailability(
                        rawPath,
                        ready: false,
                        state.Cause);
                    if (unavailable is not null)
                    {
                        await WriteRefusalAsync(context, unavailable);
                        return;
                    }
                }
            }
        }

        await next(context);
    }

    private static async Task WriteRefusalAsync(HttpContext context, M365TargetGatePolicy.Refusal refusal)
    {
        var buffer = new ArrayBufferWriter<byte>(160);
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            if (refusal.Dialect == ErrorDialectKind.Anthropic)
            {
                writer.WriteString("type", "error");
            }

            writer.WriteStartObject("error");
            writer.WriteString("message", refusal.Message);
            writer.WriteString("type", "invalid_request_error");
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        context.Response.StatusCode = refusal.Status;
        context.Response.ContentType = "application/json;charset=utf-8";
        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }
}
