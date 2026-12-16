using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.TokenStatus;

/// <summary>ghc-proxy token/handler.ts: the Copilot token currently held, with no refresh.</summary>
public sealed class TokenStatusHandler
{
    private readonly IUpstreamBearerSource _bearerSource;

    public TokenStatusHandler(IUpstreamBearerSource bearerSource)
    {
        ArgumentNullException.ThrowIfNull(bearerSource);
        _bearerSource = bearerSource;
    }

    public async Task HandleAsync(HttpContext context)
    {
        var buffer = new ArrayBufferWriter<byte>(96);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (_bearerSource.CurrentToken is { } token)
            {
                writer.WriteString("token", token);
            }
            else
            {
                writer.WriteNull("token");
            }

            writer.WriteEndObject();
        }

        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }
}
