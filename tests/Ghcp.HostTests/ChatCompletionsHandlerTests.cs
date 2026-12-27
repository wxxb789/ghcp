using System.Text;
using System.Text.Json;
using Ghcp.Features.ChatCompletions;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.RequestBody;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.AspNetCore.Http;

namespace Ghcp.HostTests;

public sealed class ChatCompletionsHandlerTests
{
    [Test]
    public async Task BadRequestBodyKeepsItsStatusCode()
    {
        ChatCompletionsHandler handler = CreateHandler();
        var context = new DefaultHttpContext();
        context.Request.Body = new ThrowingRequestBodyStream(new BadHttpRequestException(
            "Request body too large. The max request body size is 33554432 bytes.", 413));
        context.Response.Body = new MemoryStream();

        await handler.HandleAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(413);

        string payload = Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement error = document.RootElement.GetProperty("error");

        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(RequestLimits.TooLargeMessage);
    }

    private static ChatCompletionsHandler CreateHandler()
    {
        var source = new StaticBearer(new UpstreamBearer(new Uri("http://127.0.0.1:1/"), "test-bearer", DateTimeOffset.UtcNow.AddHours(1)));
        var dispatcher = new UpstreamDispatcher(
            new UnreachableHttpClientFactory(),
            CopilotHeaders.FallbackEditorVersion);
        var catalog = new ModelCatalog(dispatcher, source);
        var accessor = HostRuntimeFixture.Accessor(source, catalog, dispatcher);
        return new ChatCompletionsHandler(new GenerativePipelineRunner(accessor, new ModelResolver(accessor)));
    }

    private sealed class StaticBearer(UpstreamBearer bearer) : IUpstreamBearerSource
    {
        public string? CurrentToken => bearer.Token;

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) => ValueTask.FromResult(bearer);

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) => ValueTask.FromResult<UpstreamBearer?>(null);
    }
}
