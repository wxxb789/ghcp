using System.Buffers;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.TokenStatus;

/// <summary>ghc-proxy token/handler.ts: the Copilot token currently held, with no refresh.</summary>
public sealed class TokenStatusHandler
{
    private readonly IUpstreamBearerSource? _bearerSource;
    private readonly AccountRuntimeAccessor? _accessor;

    public TokenStatusHandler(IUpstreamBearerSource bearerSource)
    {
        ArgumentNullException.ThrowIfNull(bearerSource);
        _bearerSource = bearerSource;
    }

    public TokenStatusHandler(AccountRuntimeAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
    }

    public async Task HandleAsync(HttpContext context)
    {
        IUpstreamBearerSource bearerSource = _accessor?.Current.Bearer ?? _bearerSource!;
        var buffer = new ArrayBufferWriter<byte>(96);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("token", bearerSource.CurrentToken);
            writer.WriteEndObject();
        }

        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }
}
