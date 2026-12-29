using System.Buffers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    public static byte[] ResponsesNonStreamBody { get; } =
        Encoding.UTF8.GetBytes(
            """{"id":"resp_mock","object":"response","status":"completed","output":[]}""");

    public static byte[] ResponsesInputTokensBody { get; } =
        Encoding.UTF8.GetBytes("""{"object":"response.input_tokens","input_tokens":42}""");

    public static byte[] ResponsesInputItemsBody { get; } =
        Encoding.UTF8.GetBytes(
            """{"object":"list","data":[],"first_id":null,"last_id":null,"has_more":false}""");

    private static async Task HandleResponsesAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockScenarioStore scenarios,
        MockControlState control,
        MockCaptureWriter capture,
        MockStreamGate gate)
    {
        byte[] requestBody = await ReadBodyAsync(context.Request, context.RequestAborted);
        MockAccount? account = CopilotAccount(context, control);
        bool credentialsValid = CopilotCredentialsValid(context, control, account);
        capture.Append(ResponsesPath, requestBody, context.Request, credentialsValid, account?.Name);
        control.IncrementPath(ResponsesPath);
        if (account is not null)
        {
            control.IncrementAccountPath(account.Name, ResponsesPath);
        }

        if (await TryWriteScriptAsync(context, control, ResponsesPath, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        if (options.TtfbMs > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(options.TtfbMs), TimeProvider.System, context.RequestAborted);
        }

        if (IsStreaming(requestBody, out bool s6Model))
        {
            // The translated-cell fixture model streams the reasoning-carrier scenario.
            await WriteSseAsync(context, scenarios.Require(s6Model ? "S6" : "S7").Response, options, gate, s6Model ? "S6" : "S7");
        }
        else
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, ResponsesNonStreamBody);
        }
    }

    private static async Task HandleResponsesInputTokensAsync(
        HttpContext context,
        MockControlState control,
        MockCaptureWriter capture)
    {
        byte[] requestBody = await ReadBodyAsync(context.Request, context.RequestAborted);
        MockAccount? account = CopilotAccount(context, control);
        bool credentialsValid = CopilotCredentialsValid(context, control, account);
        capture.Append(ResponsesInputTokensPath, requestBody, context.Request, credentialsValid, account?.Name);
        control.IncrementPath(ResponsesInputTokensPath);
        if (account is not null)
        {
            control.IncrementAccountPath(account.Name, ResponsesInputTokensPath);
        }

        if (await TryWriteScriptAsync(context, control, ResponsesInputTokensPath, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, ResponsesInputTokensBody);
    }

    private static async Task HandleResponsesRetrieveAsync(
        HttpContext context,
        string id,
        MockControlState control,
        MockCaptureWriter capture)
    {
        string path = RawPath(context);
        MockAccount? account = CopilotAccount(context, control);
        bool credentialsValid = CopilotCredentialsValid(context, control, account);
        capture.Append(path, [], context.Request, credentialsValid, account?.Name);
        control.IncrementPath(path);
        if (account is not null)
        {
            control.IncrementAccountPath(account.Name, path);
        }

        if (await TryWriteScriptAsync(context, control, path, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        await WriteResponseObjectAsync(context, StatusCodes.Status200OK, id, "response");
    }

    private static async Task HandleResponsesDeleteAsync(
        HttpContext context,
        string id,
        MockControlState control,
        MockCaptureWriter capture)
    {
        string path = RawPath(context);
        MockAccount? account = CopilotAccount(context, control);
        bool credentialsValid = CopilotCredentialsValid(context, control, account);
        capture.Append(path, [], context.Request, credentialsValid, account?.Name);
        control.IncrementPath(path);
        if (account is not null)
        {
            control.IncrementAccountPath(account.Name, path);
        }

        if (await TryWriteScriptAsync(context, control, path, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        await WriteResponseObjectAsync(context, StatusCodes.Status200OK, id, "response.deleted", deleted: true);
    }

    private static async Task HandleResponsesInputItemsAsync(
        HttpContext context,
        string id,
        MockControlState control,
        MockCaptureWriter capture)
    {
        string path = RawPath(context);
        MockAccount? account = CopilotAccount(context, control);
        bool credentialsValid = CopilotCredentialsValid(context, control, account);
        capture.Append(path, [], context.Request, credentialsValid, account?.Name);
        control.IncrementPath(path);
        if (account is not null)
        {
            control.IncrementAccountPath(account.Name, path);
        }

        if (await TryWriteScriptAsync(context, control, path, account?.Name))
        {
            return;
        }

        if (control.ErrorStatus is int status)
        {
            await WriteErrorAsync(context, status);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, ResponsesInputItemsBody);
    }

    private static string RawPath(HttpContext context)
    {
        string raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? string.Empty;
        if (raw.Length == 0)
        {
            raw = context.Request.Path.Value ?? string.Empty;
        }

        int query = raw.IndexOf('?', StringComparison.Ordinal);
        return query >= 0 ? raw[..query] : raw;
    }

    private static Task WriteResponseObjectAsync(
        HttpContext context,
        int status,
        string id,
        string objectKind,
        bool deleted = false)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id);
            writer.WriteString("object", objectKind);
            if (deleted)
            {
                writer.WriteBoolean("deleted", true);
            }
            else
            {
                writer.WriteString("status", "completed");
                writer.WriteStartArray("output");
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return WriteJsonAsync(context, status, buffer.WrittenSpan.ToArray());
    }

}
