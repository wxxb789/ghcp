using System.IO.Pipelines;
using System.Net.Http.Headers;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.GenerativePipeline;

public sealed class GenerativePipelineRunner
{
    private readonly UpstreamDispatcher _dispatcher;
    private readonly IUpstreamBearerSource _bearerSource;

    public GenerativePipelineRunner(UpstreamDispatcher dispatcher, IUpstreamBearerSource bearerSource)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(bearerSource);

        _dispatcher = dispatcher;
        _bearerSource = bearerSource;
    }

    public Task ExecuteAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        PassthroughDecision decision = PassthroughDecision.ForForwardRaw(clientProtocol, UpstreamWire.CopilotChat);

        return decision.Tier switch
        {
            PassthroughTier.ForwardRaw => ForwardRawAsync(context, decision, requestBody, cancellationToken),
            _ => throw new NotSupportedException($"passthrough tier {decision.Tier} is not implemented"),
        };
    }

    private static string PathFor(UpstreamWire wire) =>
        wire switch
        {
            UpstreamWire.CopilotChat => "chat/completions",
            _ => throw new NotSupportedException($"upstream wire {wire} is not implemented"),
        };

    private async Task ForwardRawAsync(
        HttpContext context,
        PassthroughDecision decision,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            PathFor(decision.Wire),
            requestBody,
            cancellationToken);

        HttpResponse response = context.Response;
        response.StatusCode = (int)upstreamResponse.StatusCode;

        if (upstreamResponse.Content.Headers.ContentType is MediaTypeHeaderValue contentType)
        {
            response.ContentType = contentType.ToString();
        }

        CopyDiagnosticHeaders(upstreamResponse, response);

        await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
        PipeReader reader = PipeReader.Create(upstreamStream);
        PipeWriter writer = response.BodyWriter;

        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);

                if (!result.Buffer.IsEmpty)
                {
                    foreach (ReadOnlyMemory<byte> segment in result.Buffer)
                    {
                        await writer.WriteAsync(segment, cancellationToken);
                    }

                    await writer.FlushAsync(cancellationToken);
                }

                reader.AdvanceTo(result.Buffer.End);

                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    // ghc-proxy src/lib/error.ts keeps these upstream diagnostics on every response; clients need them for
    // retry pacing (parity-matrix.md, "Upstream HTTP error").
    private static void CopyDiagnosticHeaders(HttpResponseMessage upstreamResponse, HttpResponse response)
    {
        foreach (KeyValuePair<string, IEnumerable<string>> header in upstreamResponse.Headers)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = new StringValues([.. header.Value]);
            }
        }
    }

    private static bool IsDiagnosticHeader(string name) =>
        name.Equals("retry-after", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-github-request-id", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-request-id", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("x-ratelimit-", StringComparison.OrdinalIgnoreCase);
}
