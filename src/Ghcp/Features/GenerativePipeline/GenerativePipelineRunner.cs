using System.IO.Pipelines;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private static readonly OpenAiChatAdapter ChatClient = new();
    private static readonly AnthropicMessagesAdapter MessagesClient = new();
    private static readonly CopilotChatAdapter ChatWire = new();
    private static readonly CopilotMessagesAdapter MessagesWire = new();

    private readonly UpstreamDispatcher _dispatcher;
    private readonly IUpstreamBearerSource _bearerSource;
    private readonly ModelResolver _modelResolver;
    private readonly ILogger<GenerativePipelineRunner>? _logger;
    private readonly bool _useFunctionApplyPatch;

    public GenerativePipelineRunner(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        ModelResolver modelResolver,
        ILogger<GenerativePipelineRunner>? logger = null,
        ResponsesShapingOptions? shapingOptions = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(bearerSource);
        ArgumentNullException.ThrowIfNull(modelResolver);

        _dispatcher = dispatcher;
        _bearerSource = bearerSource;
        _modelResolver = modelResolver;
        _logger = logger;
        _useFunctionApplyPatch = shapingOptions?.UseFunctionApplyPatch ?? true;
    }

    public Task<PatchOutcome?> ExecuteAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        CancellationToken cancellationToken) =>
        ExecuteAsync(context, clientProtocol, RequestBufferLease.ReadAsync, cancellationToken);

    internal async Task<PatchOutcome?> ExecuteAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        Func<PipeReader, CancellationToken, ValueTask<RequestBufferLease>> readLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        RequestBufferLease? lease = null;
        try
        {
            lease = await readLease(context.Request.BodyReader, cancellationToken);
            PatchOutcome outcome;
            if (clientProtocol == ChatClient.Protocol)
            {
                outcome = await ExecuteChatAsync(context, lease, cancellationToken);
            }
            else if (clientProtocol == MessagesClient.Protocol)
            {
                outcome = await ExecuteMessagesAsync(context, lease, cancellationToken);
            }
            else if (clientProtocol == ClientProtocol.OpenAiResponses)
            {
                outcome = await ExecuteResponsesAsync(context, lease, cancellationToken);
            }
            else
            {
                throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Unsupported client protocol"));
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                await context.Response.StartAsync(cancellationToken);
            }

            return outcome;
        }
        catch (Exception ex)
        {
            ProxyError? error = ProxyErrorMapping.Map(ex, cancellationToken.IsCancellationRequested);
            if (error is not null)
            {
                if (context.Response.HasStarted)
                {
                    context.Abort();
                }
                else if (clientProtocol == MessagesClient.Protocol)
                {
                    await AnthropicErrorEncoder.WriteAsync(context, error);
                }
                else
                {
                    await OpenAiErrorEncoder.WriteAsync(context, error);
                }
            }

            return null;
        }
        finally
        {
            lease?.Dispose();
        }
    }

    // ghcp forwards upstream diagnostics on every response; ghc-proxy copies only retry-after and only
    // on errors and sets its own x-request-id (server.ts:295). Recorded as delta diagnostic-headers.
    private static void CopyDiagnosticHeaders(HttpResponseMessage upstreamResponse, HttpResponse response)
    {
        foreach (KeyValuePair<string, IEnumerable<string>> header in upstreamResponse.Headers)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = new StringValues(header.Value.ToArray());
            }
        }

        foreach (KeyValuePair<string, IEnumerable<string>> header in upstreamResponse.Content.Headers)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = new StringValues(header.Value.ToArray());
            }
        }
    }

    private static bool IsDiagnosticHeader(string name) =>
        name.Equals("retry-after", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-github-request-id", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-request-id", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("x-ratelimit-", StringComparison.OrdinalIgnoreCase);
}
