using System.Buffers;
using System.IO.Pipelines;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.GenerativePipeline;

public static class GenerativePipelineRunner
{
    public static Task ExecuteAsync(
        HttpContext context,
        PassthroughDecision decision,
        CopilotUpstreamAccess access,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        return decision.Tier switch
        {
            PassthroughTier.ForwardRaw => ForwardRawAsync(context, access, requestBody, cancellationToken),
            _ => throw new NotSupportedException($"passthrough tier {decision.Tier} is not implemented"),
        };
    }

    private static async Task ForwardRawAsync(
        HttpContext context,
        CopilotUpstreamAccess access,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        using var upstreamResponse = await access.Dispatcher.PostAsync(
            access.Upstream,
            "chat/completions",
            requestBody,
            cancellationToken);

        HttpResponse response = context.Response;
        response.StatusCode = (int)upstreamResponse.StatusCode;

        if (upstreamResponse.Content.Headers.ContentType is MediaTypeHeaderValue contentType)
        {
            response.ContentType = contentType.ToString();
        }

        await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
        PipeReader reader = PipeReader.Create(upstreamStream);
        PipeWriter writer = response.BodyWriter;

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

        await reader.CompleteAsync();
    }
}
