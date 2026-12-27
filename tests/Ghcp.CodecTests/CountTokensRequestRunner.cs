using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.MessagesCountTokens;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.AspNetCore.Http;

namespace Ghcp.CodecTests;

/// <summary>
/// Runs one `Fixtures/MessagesCountTokens` case the way the route does: catalog and fallback from the
/// case's meta, the handler over an in-memory request, and — for the payload-shape cases — the count-mode
/// Chat body the handler counted.
/// </summary>
internal static class CountTokensRequestRunner
{
    public static async Task<(int Status, string Body)> RunAsync(
        JsonElement meta,
        byte[] requestBody,
        CancellationToken ct)
    {
        (ModelResolver resolver, AccountRuntimeAccessor accessor) = await ResolverAsync(meta, ct);
        var handler = new MessagesCountTokensHandler(resolver, accessor, ModelRoutingOptions.Empty);
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/v1/messages/count_tokens";
        context.Request.ContentType = "application/json";
        if (meta.TryGetProperty("anthropicBeta", out JsonElement beta) && beta.GetString() is { } value)
        {
            context.Request.Headers["anthropic-beta"] = value;
        }

        context.Request.Body = new MemoryStream(requestBody);
        context.Response.Body = new MemoryStream();

        await handler.HandleAsync(context);

        return (context.Response.StatusCode, Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()));
    }

    public static async Task<(ModelResolver Resolver, AccountRuntimeAccessor Accessor)> ResolverAsync(
        JsonElement meta,
        CancellationToken ct)
    {
        JsonElement catalog = meta.GetProperty("catalog");
        string modelsJson = "{\"data\":" + catalog.GetRawText() + "}";
        var upstream = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(modelsJson, Encoding.UTF8, "application/json"),
        });
        var modelCatalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(upstream), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await modelCatalog.InitializeAsync(ct);

        ModelFallbackSelection selection = ModelFallbackSelection.CreateDefault();
        if (meta.TryGetProperty("fallback", out JsonElement fallback))
        {
            selection = new ModelFallbackSelection
            {
                ClaudeOpus = Sourced(fallback, "opus", selection.ClaudeOpus),
                ClaudeSonnet = Sourced(fallback, "sonnet", selection.ClaudeSonnet),
                ClaudeHaiku = Sourced(fallback, "haiku", selection.ClaudeHaiku),
            };
        }

        AccountRuntimeAccessor accessor = CodecRuntimeFixture.Accessor(modelCatalog);
        return (new ModelResolver(accessor, selection), accessor);
    }

    private static Sourced<string?> Sourced(JsonElement fallback, string name, Sourced<string?> current) =>
        fallback.TryGetProperty(name, out JsonElement value)
            ? new Sourced<string?>(value.GetString(), GhcpOptionSource.Environment)
            : current;

    /// <summary>
    /// The exact bytes the handler counted, rebuilt from the request: validate in count mode, decode,
    /// strip the built-ins and the output format, then encode in token-count mode.
    /// </summary>
    public static async Task<(byte[] Body, ConversationRequest Request, TokenCountResult Count)> BuildAsync(
        JsonElement meta,
        byte[] requestBody,
        CancellationToken ct)
    {
        (ModelResolver resolver, _) = await ResolverAsync(meta, ct);
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            requestBody,
            "application/json",
            acceptToolReference: false,
            AnthropicMessagesValidationMode.CountTokens);
        if (validation.Facts is null || validation.Error is not null)
        {
            throw new InvalidOperationException("the case's request is not valid in count mode: " + validation.Error);
        }

        using RequestBufferLease lease = await LeaseAsync(requestBody, ct);
        ConversationRequest request = AnthropicMessagesRequestDecoder.Decode(
            lease,
            validation.Facts,
            validation.Facts.Model,
            new CopilotRequestContext());
        var functions = new List<ConversationToolDeclaration>();
        var names = new List<string>();
        var uncalibrated = new List<ReadOnlyMemory<byte>>();
        long calibrated = 0;
        foreach (ConversationToolDeclaration tool in request.Tools ?? [])
        {
            if (tool is ConversationToolDeclaration.FunctionTool function)
            {
                functions.Add(function);
                names.Add(function.Name.Decode());
            }
            else if (tool is ConversationToolDeclaration.BuiltinTool builtin)
            {
                switch (builtin.WireTag.Decode())
                {
                    case "browser_toolset_20260801":
                        calibrated += 7550;
                        break;
                    case "computer_toolset_20260801":
                        calibrated += 4590;
                        break;
                    default:
                        uncalibrated.Add(builtin.Raw.Memory);
                        break;
                }
            }
        }

        request = request with { Tools = [.. functions], OutputFormat = null };
        ModelResolutionResult resolution = resolver.Resolve(request.RequestedModel, ModelResolutionScope.Messages);
        if (resolution.Model is null)
        {
            throw new InvalidOperationException("the case's model does not resolve");
        }

        request = request with { ResolvedModel = resolution.ResolvedModel };
        CopilotChatEncodedRequest encoded = CopilotChatRequestEncoder.Encode(request, CopilotChatEncoderMode.CountTokens);
        TokenCountResult count = TokenCounter.Count(new TokenCountParameters(encoded.Body, request.RequestedModel)
        {
            RequestedEncoding = resolution.Model.Capabilities?.TokenizerName,
            AnthropicBeta = meta.TryGetProperty("anthropicBeta", out JsonElement beta) ? beta.GetString() : null,
            FunctionToolNames = [.. names],
            CalibratedBuiltinTokens = calibrated,
            UncalibratedBuiltinTools = [.. uncalibrated],
        });

        return (encoded.Body.ToArray(), request, count);
    }

    /// <summary>Counts a counter-level case's hand-written Chat body.</summary>
    public static TokenCountResult CountChatBody(JsonElement meta, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ReadOnlyMemory<byte> body = Encoding.UTF8.GetBytes(meta.GetProperty("chatBody").GetRawText());
        return TokenCounter.Count(new TokenCountParameters(body, meta.GetProperty("model").GetString()!)
        {
            RequestedEncoding = meta.TryGetProperty("requestedEncoding", out JsonElement encoding) ? encoding.GetString() : null,
            AnthropicBeta = meta.TryGetProperty("anthropicBeta", out JsonElement beta) ? beta.GetString() : null,
            FunctionToolNames = meta.TryGetProperty("functionToolNames", out JsonElement names)
                ? [.. names.EnumerateArray().Select(static item => item.GetString()!)]
                : [],
        });
    }

    private static async Task<RequestBufferLease> LeaseAsync(byte[] body, CancellationToken ct)
    {
        var pipe = new System.IO.Pipelines.Pipe();
        await pipe.Writer.WriteAsync(body, ct);
        await pipe.Writer.CompleteAsync();
        return await RequestBufferLease.ReadAsync(pipe.Reader, ct);
    }
}
