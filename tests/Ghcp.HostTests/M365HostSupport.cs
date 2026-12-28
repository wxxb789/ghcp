using System.Buffers;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;

namespace Ghcp.HostTests;

internal static class M365HostSupport
{
    internal const string DefaultEndpoint = "https://loki.delve.office.com/api/v1/llmapi";
    internal const string SecondEndpoint = "https://df.loki.delve.office.com/api/v1/llmapi";
    private static readonly string[] BothEndpoints = ["/v1/messages", "/responses"];

    internal static UpstreamDispatcher Dispatcher(TimeProvider time, HttpMessageHandler? handler = null) =>
        new(
            new HostCatalogFactory(handler ?? new HostCatalogHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))),
            CopilotHeaders.FallbackEditorVersion,
            time);

    internal static string CatalogJson(params string[] ids)
    {
        string[] selected = ids.Length == 0 ? ["claude-opus-5.5"] : ids;
        return CatalogJson(selected.Select(static id => (id, BothEndpoints)).ToArray());
    }

    internal static string CatalogJson(params (string Id, string[] Endpoints)[] entries)
    {
        (string Id, string[] Endpoints)[] selected = entries.Length == 0
            ? [("claude-opus-5.5", ["/v1/messages"])]
            : entries;
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("data");
            foreach ((string id, string[] endpoints) in selected)
            {
                writer.WriteStartObject();
                writer.WriteString("id", id);
                writer.WriteString("name", id);
                writer.WriteString("vendor", "Anthropic");
                writer.WriteString("version", "1");
                writer.WriteBoolean("preview", false);
                writer.WriteBoolean("model_picker_enabled", true);
                writer.WriteStartArray("supported_endpoints");
                foreach (string endpoint in endpoints)
                {
                    writer.WriteStringValue(endpoint);
                }

                writer.WriteEndArray();
                writer.WriteStartObject("capabilities");
                writer.WriteString("family", "claude-opus-5");
                writer.WriteString("tokenizer", "cl100k");
                writer.WriteStartObject("limits");
                writer.WriteNumber("max_output_tokens", 128_000);
                writer.WriteNumber("max_context_window_tokens", id.EndsWith(".5", StringComparison.Ordinal) ? 1_000_000 : 200_000);
                writer.WriteNumber("max_prompt_tokens", id.EndsWith(".5", StringComparison.Ordinal) ? 1_000_000 : 200_000);
                writer.WriteEndObject();
                writer.WriteStartObject("supports");
                writer.WriteBoolean("tool_calls", true);
                writer.WriteBoolean("parallel_tool_calls", true);
                writer.WriteBoolean("streaming", true);
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static RoutedAccountStartupInput Route(M365BrokerOptions? options = null, Uri? endpoint = null)
    {
        var routing = new AccountRoutingConfig(
            "localhost",
            AccountRoutingCompiler.ReservedM365Target,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["m365.localhost"] = AccountRoutingCompiler.ReservedM365Target,
            });
        return RoutedAccountStartup.Prepare(
            routing,
            new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal),
            new Uri("https://github.api.test/"),
            "individual",
            m365: new RoutedM365Settings(
                options ?? new M365BrokerOptions(["winrt"]),
                endpoint ?? new Uri(DefaultEndpoint)));
    }

    internal static Task<TestApp> StartM365Async(
        IReadOnlyList<IM365TokenBroker> brokers,
        string modelsBody,
        Func<HttpMessageHandler, HttpMessageHandler>? wrapPrimary = null,
        Uri? endpoint = null,
        bool crossWireReach = true,
        TimeProvider? timeProvider = null) =>
        HostFixture.StartAsync(
            routed: Route(endpoint: endpoint),
            m365Brokers: brokers,
            modelsBody: modelsBody,
            wrapPrimary: wrapPrimary,
            crossWireReach: crossWireReach,
            timeProvider: timeProvider,
            upstreamQueueMaxRetries: 0);

    internal sealed record M365CapturedRequest(
        string Method,
        string Host,
        string Path,
        Dictionary<string, string> Headers);

    internal static Func<HttpMessageHandler, HttpMessageHandler> Capture(
        List<M365CapturedRequest> captured,
        Func<HttpRequestMessage, HttpResponseMessage?>? intercept = null)
    {
        return inner => new DelegateHttpHandler(async (outgoing, token) =>
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Add(IEnumerable<KeyValuePair<string, IEnumerable<string>>> source)
            {
                foreach ((string name, IEnumerable<string> values) in source)
                {
                    headers[name] = string.Join(",", values);
                }
            }

            Add(outgoing.Headers);
            if (outgoing.Content is not null)
            {
                Add(outgoing.Content.Headers);
            }

            // Buffer the body so the captured handler can inspect it without consuming the forwarded request.
            if (outgoing.Content is not null)
            {
                await outgoing.Content.LoadIntoBufferAsync(token);
            }

            lock (captured)
            {
                captured.Add(new M365CapturedRequest(
                    outgoing.Method.Method,
                    outgoing.RequestUri?.Host ?? string.Empty,
                    outgoing.RequestUri?.AbsolutePath ?? string.Empty,
                    headers));
            }

            if (intercept?.Invoke(outgoing) is { } response)
            {
                return response;
            }

            using var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return await invoker.SendAsync(outgoing, token);
        });
    }

    internal static Task<HttpResponseMessage> PostJsonAsync(
        HttpClient client,
        string path,
        string body,
        CancellationToken ct,
        params (string Name, string Value)[] headers)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        foreach ((string name, string value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }
}
