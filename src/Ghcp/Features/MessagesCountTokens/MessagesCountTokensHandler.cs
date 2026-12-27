using System.Buffers;
using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.MessagesCountTokens;

/// <summary>
/// `POST /v1/messages/count_tokens` (`count-tokens-handler.ts:41-114`): validate in count mode, guard, strip
/// the built-in tools and the output format, count the token-count Chat body, answer `{"input_tokens":N}`.
/// No upstream call exists on this path.
/// </summary>
public sealed class MessagesCountTokensHandler
{
    private const long BrowserToolsetTokens = 7_550;
    private const long ComputerToolsetTokens = 4_590;
    private const string BrowserToolsetTag = "browser_toolset_20260801";
    private const string ComputerToolsetTag = "computer_toolset_20260801";

    private static readonly AnthropicMessagesAdapter Adapter = new();

    private readonly ModelResolver _resolver;
    private readonly AccountRuntimeAccessor _accessor;
    private readonly ModelRoutingOptions _modelRouting;
    private readonly RequestPolicyOptions _requestPolicies;
    private readonly RequestActivityAccessor? _activity;

    public MessagesCountTokensHandler(
        ModelResolver resolver,
        AccountRuntimeAccessor accessor,
        ModelRoutingOptions modelRouting,
        RequestPolicyOptions? requestPolicies = null,
        RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(modelRouting);
        _resolver = resolver;
        _accessor = accessor;
        _modelRouting = modelRouting;
        _requestPolicies = requestPolicies ?? RequestPolicyOptions.Default;
        _activity = activity;
    }

    public async Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        CancellationToken cancellationToken = context.RequestAborted;
        RequestActivityRecorder? recorder = _activity?.Current;
        try
        {
            await HandleCoreAsync(context, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            recorder?.MarkAborted();
        }
        catch (ConversationTranslationException failure)
        {
            ProxyError mapped = Adapter.MapTranslationFailure(failure, UpstreamWire.CopilotChat);
            recorder?.RecordError(RequestErrorSanitizer.SanitizeObservedError(failure, "HTTP", mapped.HttpStatus));
            await WriteFailureAsync(context, mapped);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested
            && ex is IOException or HttpRequestException or SocketException or ObjectDisposedException)
        {
            recorder?.MarkAborted();
            return;
        }
        catch (Exception ex)
        {
            ProxyError? error = ProxyErrorMapping.Map(ex, cancellationToken.IsCancellationRequested);
            if (error is null)
            {
                throw;
            }

            if (recorder is not null)
            {
                recorder.RecordError(ex is ProxyErrorException { Error.Kind: ProxyErrorKind.InvalidRequest }
                    ? RequestErrorSanitizer.SanitizeObservedError(ex, "VALIDATION", error.HttpStatus)
                    : RequestErrorSanitizer.SanitizeObservedError(ex, "HTTP", error.HttpStatus));
            }

            await WriteFailureAsync(context, error);
        }
    }

    private static async Task WriteFailureAsync(HttpContext context, ProxyError error)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }

        await AnthropicErrorEncoder.WriteAsync(context, error);
    }

    private async Task HandleCoreAsync(HttpContext context, CancellationToken cancellationToken)
    {
        IRequestGuard? guard = _accessor.Current.Guard;
        using RequestBufferLease lease = await RequestBufferLease.ReadAsync(context.Request.BodyReader, cancellationToken);
        ReadOnlyMemory<byte> body = lease.Memory;
        string? contentType = context.Request.ContentType;

        // A body that never reaches the validator must not spend a guard slot (0012's rule).
        JsonRewriteParseResult? parsed = AnthropicMessagesRequestValidator.ParseSyntax(body, contentType);
        if (parsed is { Success: false })
        {
            throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
        }

        if (guard is not null)
        {
            await guard.AcquireAsync(ErrorDialectKind.Anthropic, cancellationToken);
        }

        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.ValidateSchema(
            body,
            contentType,
            parsed,
            acceptToolReference: _requestPolicies.AcceptToolReference,
            AnthropicMessagesValidationMode.CountTokens);
        if (validation.Error is { } invalid)
        {
            throw new ProxyErrorException(invalid);
        }

        _activity?.Current?.RecordRequestedModel(validation.Facts!.Model);

        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        ConversationRequest counted = AnthropicMessagesRequestDecoder.Decode(
            lease,
            validation.Facts!,
            validation.Facts!.Model,
            clientContext);

        var functionTools = new List<ConversationToolDeclaration>();
        var functionToolNames = new List<string>();
        var uncalibrated = new List<ReadOnlyMemory<byte>>();
        long calibrated = 0;
        foreach (ConversationToolDeclaration declaration in counted.Tools ?? [])
        {
            if (declaration is not ConversationToolDeclaration.BuiltinTool builtin)
            {
                functionTools.Add(declaration);
                if (declaration is ConversationToolDeclaration.FunctionTool function)
                {
                    functionToolNames.Add(function.Name.Decode());
                }

                continue;
            }

            switch (builtin.WireTag.Decode())
            {
                case BrowserToolsetTag:
                    calibrated += BrowserToolsetTokens;
                    break;
                case ComputerToolsetTag:
                    calibrated += ComputerToolsetTokens;
                    break;
                default:
                    uncalibrated.Add(builtin.Raw.Memory);
                    break;
            }
        }

        // Stripping first is what lets the Chat encoder express a count request: the output format and the
        // built-in tools then contribute to the count instead of raising the translated path's 400.
        counted = counted with { Tools = [.. functionTools], OutputFormat = null };
        CopilotChatRequestEncoder.RequireExpressible(counted);

        ModelResolutionResult resolution = ModelRoutingResolver.Resolve(
            _resolver,
            _accessor.Current.Catalog,
            _modelRouting,
            counted.RequestedModel,
            ModelResolutionScope.Messages,
            messagesFacts: null);
        if (resolution.Model is null)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                "The selected model could not be resolved.",
                Param: "model"));
        }

        counted = counted with { ResolvedModel = resolution.ResolvedModel };
        CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(counted, CopilotChatEncoderMode.CountTokens);
        TokenCountResult count = TokenCounter.Count(new TokenCountParameters(encoded.Body, counted.RequestedModel)
        {
            RequestedEncoding = resolution.Model.Capabilities?.TokenizerName,
            AnthropicBeta = AnthropicBeta(context),
            FunctionToolNames = [.. functionToolNames],
            CalibratedBuiltinTokens = calibrated,
            UncalibratedBuiltinTools = [.. uncalibrated],
        });

        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/json";
        byte[] payload = EncodeCount(count.TotalTokens);
        await context.Response.StartAsync(cancellationToken);
        await context.Response.Body.WriteAsync(payload, cancellationToken);
    }

    private static string? AnthropicBeta(HttpContext context) =>
        context.Request.Headers.TryGetValue("anthropic-beta", out Microsoft.Extensions.Primitives.StringValues values)
            ? values.ToString()
            : null;

    private static byte[] EncodeCount(long inputTokens)
    {
        var buffer = new ArrayBufferWriter<byte>(32);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("input_tokens", inputTokens);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
