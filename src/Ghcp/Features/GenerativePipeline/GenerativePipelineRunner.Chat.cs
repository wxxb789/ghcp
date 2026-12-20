using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private async Task<PatchOutcome> ExecuteChatAsync(
        HttpContext context,
        RequestBufferLease lease,
        CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> requestBody = lease.Memory;
        OpenAiChatValidationResult validation = ChatClient.Validate(
            requestBody,
            context.Request.ContentType);
        if (validation.Error is { } error)
        {
            throw new ProxyErrorException(error);
        }

        OpenAiChatRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = _modelResolver.Resolve(facts.Model);
        SelectedWire selection = WireSelector.Select(
            ChatClient.Protocol, facts.GenericFacts, new ModelProfile(resolution.Model, resolution.Reason));
        if (selection.Rejection is { } rejection)
        {
            throw new ProxyErrorException(rejection);
        }

        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        CopilotChatPatchPlan plan = ChatWire.BuildPassthrough(facts, resolution, clientContext);
        ReadOnlyMemory<byte> bodyWithoutBom = facts.HadBom ? requestBody[3..] : requestBody;
        using var output = new JsonRewriteBuffer(Math.Max(256, bodyWithoutBom.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            bodyWithoutBom,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            output);
        ReadOnlyMemory<byte> transportBody = rewritten.BodyChanged
            ? rewritten.Body
            : lease.TransportMemory(facts.HadBom ? 3 : 0);
        HttpResponse response = context.Response;
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            ChatWire.Path,
            transportBody,
            cancellationToken,
            plan.Headers);
        CopyDiagnosticHeaders(upstreamResponse, response);

        if (!upstreamResponse.IsSuccessStatusCode)
        {
            throw await UpstreamFailureException.FromResponseAsync(
                "Failed to create chat completions",
                upstreamResponse,
                cancellationToken);
        }

        var effects = new List<string>(plan.Effects);
        if (facts.StreamTrue)
        {
            await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
            bool unprojectable = await CopilotChatResponseShaper.WriteStreamAsync(response, upstreamStream, cancellationToken);
            if (unprojectable)
            {
                effects.Add("stream_frame_unprojectable");
            }
        }
        else
        {
            byte[] upstreamBody = await upstreamResponse.Content.ReadAsByteArrayAsync(cancellationToken);
            await CopilotChatResponseShaper.WriteNonStreamAsync(response, upstreamBody, cancellationToken);
        }

        return new PatchOutcome(plan.Headers, effects, selection);
    }
}
