using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public static class MockEndpointMap
{
    public const string TokenPath = "/copilot_internal/v2/token";

    public const string ChatPath = "/chat/completions";

    public const string ControlPath = "/__mock/control";

    public static byte[] UpstreamErrorBody { get; } =
        Encoding.UTF8.GetBytes("""{"error":{"message":"mock upstream error","type":"upstream_error"}}""");

    public static byte[] UnauthorizedBody { get; } =
        Encoding.UTF8.GetBytes("""{"message":"mock upstream rejected the credentials"}""");

    public static (string Name, string Value)[] ErrorHeaders { get; } =
    [
        ("retry-after", "7"),
        ("x-ratelimit-remaining", "0"),
        ("x-github-request-id", "mock-request-id-0001"),
        ("x-request-id", "mock-correlation-0001"),
    ];

    public static void Map(WebApplication app)
    {
        app.MapGet(TokenPath, HandleTokenAsync);
        app.MapPost(ChatPath, HandleChatAsync);
        app.MapPost(ControlPath, HandleControlAsync);
    }

    private static async Task HandleTokenAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockCaptureWriter capture)
    {
        bool credentialsValid = MockCredentials.AcceptsGitHubToken(context.Request);
        capture.Append(TokenPath, [], context.Request, credentialsValid);

        if (options.TokenStatus is int status)
        {
            await WriteJsonAsync(context, status, UpstreamErrorBody);
            return;
        }

        if (!credentialsValid)
        {
            await WriteJsonAsync(context, StatusCodes.Status401Unauthorized, UnauthorizedBody);
            return;
        }

        if (options.TokenBody is string tokenBody)
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, Encoding.UTF8.GetBytes(tokenBody));
            return;
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        string apiBase = options.ApiBaseOverride ?? MockUpstreamApplication.BuildUrl(options.Port);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("token", MockCredentials.CopilotBearer);
            writer.WriteNumber("expires_at", 1765942800);
            writer.WriteNumber("refresh_in", 1500);
            writer.WriteStartObject("endpoints");
            writer.WriteString("api", apiBase);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, buffer.WrittenSpan.ToArray());
    }

    private static async Task HandleChatAsync(
        HttpContext context,
        MockUpstreamOptions options,
        MockScenarioStore scenarios,
        MockControlState control,
        MockCaptureWriter capture,
        MockStreamGate gate)
    {
        byte[] requestBody = await ReadBodyAsync(context.Request, context.RequestAborted);
        bool credentialsValid = MockCredentials.AcceptsCopilotRequest(context.Request);
        capture.Append(ChatPath, requestBody, context.Request, credentialsValid);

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
            await Task.Delay(options.TtfbMs, context.RequestAborted);
        }

        if (IsStreaming(requestBody))
        {
            await WriteSseAsync(context, scenarios.Require("S2").Response, options, gate);
        }
        else
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, scenarios.Require("S1").Response);
        }
    }

    private static async Task HandleControlAsync(HttpContext context, MockControlState control)
    {
        byte[] body = await ReadBodyAsync(context.Request, context.RequestAborted);
        int? errorStatus = null;

        using (JsonDocument document = JsonDocument.Parse(body))
        {
            if (document.RootElement.TryGetProperty("errorStatus", out JsonElement property)
                && property.ValueKind == JsonValueKind.Number)
            {
                errorStatus = property.GetInt32();
            }
        }

        control.SetErrorStatus(errorStatus);
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        await request.Body.CopyToAsync(stream, cancellationToken);
        return stream.ToArray();
    }

    private static Task WriteJsonAsync(HttpContext context, int status, byte[] body)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        return context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();
    }

    private static Task WriteErrorAsync(HttpContext context, int status)
    {
        foreach ((string name, string value) in ErrorHeaders)
        {
            context.Response.Headers[name] = value;
        }

        return WriteJsonAsync(context, status, UpstreamErrorBody);
    }

    private static async Task WriteSseAsync(
        HttpContext context,
        byte[] response,
        MockUpstreamOptions options,
        MockStreamGate gate)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";

        Stream body = context.Response.Body;
        int start = 0;
        bool firstFrame = true;

        while (start < response.Length)
        {
            int end = FindFrameEnd(response, start);
            await body.WriteAsync(response.AsMemory(start, end - start), context.RequestAborted);
            await body.FlushAsync(context.RequestAborted);
            start = end;

            if (firstFrame && options.HoldStreamUntilReleased)
            {
                firstFrame = false;
                await gate.Released.WaitAsync(context.RequestAborted);
            }
            else if (options.InterEventMs > 0 && start < response.Length)
            {
                await Task.Delay(options.InterEventMs, context.RequestAborted);
            }
        }
    }

    private static int FindFrameEnd(byte[] response, int start)
    {
        for (int i = start; i + 1 < response.Length; i++)
        {
            if (response[i] == (byte)'\n' && response[i + 1] == (byte)'\n')
            {
                return i + 2;
            }
        }

        return response.Length;
    }

    private static bool IsStreaming(byte[] body)
    {
        var reader = new Utf8JsonReader(body);

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("stream"))
            {
                return reader.Read() && reader.TokenType == JsonTokenType.True;
            }

            reader.Skip();
        }

        return false;
    }
}
