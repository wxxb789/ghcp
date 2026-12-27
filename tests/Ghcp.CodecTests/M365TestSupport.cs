using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.CodecTests;

internal static class M365TestSupport
{
    internal const string Endpoint = "https://loki.delve.office.com/api/v1/llmapi";

    internal static readonly JsonDocument Oracle =
        JsonDocument.Parse(File.ReadAllBytes(M365TargetEvidence.FixturePath("m365-oracle.json")));

    internal static IUpstreamBearerSource Bearer(string endpoint = Endpoint, string token = "FAKE-M365-TEST-TOKEN") =>
        new M365FixedBearer(new Uri(endpoint), token);

    internal static UpstreamDispatcher Dispatcher(
        HttpMessageHandler handler,
        TimeProvider? timeProvider = null) =>
        new(
            new CatalogHttpClientFactory(handler),
            CopilotHeaders.FallbackEditorVersion,
            timeProvider);

    internal static string ProjectJson(IReadOnlyList<CopilotModel> models)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartArray();
            foreach (CopilotModel model in models)
            {
                CopilotModelCapabilities? capabilities = model.Capabilities;
                CopilotModelLimits? limits = capabilities?.Limits;
                CopilotModelSupports? supports = capabilities?.Supports;
                writer.WriteStartObject();
                writer.WriteString("id", model.Id.GetString());
                writer.WriteString("name", model.Name.GetString());
                writer.WriteString("vendor", model.Vendor.GetString());
                writer.WriteString("version", model.Version.GetString());
                writer.WriteBoolean("preview", model.Preview.GetBoolean());
                writer.WriteBoolean("model_picker_enabled", model.PickerEnabled.GetBoolean());
                writer.WriteStartArray("supported_endpoints");
                foreach (string endpoint in model.SupportedEndpoints ?? [])
                {
                    writer.WriteStringValue(endpoint);
                }

                writer.WriteEndArray();
                writer.WriteString("family", capabilities?.Family.GetString());
                writer.WriteString("tokenizer", capabilities?.Tokenizer.GetString());
                writer.WriteStartObject("limits");
                if (limits?.MaxOutputTokens.ValueKind == JsonValueKind.Number)
                {
                    writer.WriteNumber("max_output_tokens", limits.MaxOutputTokens.GetInt64());
                }

                if (limits?.MaxContextWindowTokens.ValueKind == JsonValueKind.Number)
                {
                    writer.WriteNumber("max_context_window_tokens", limits.MaxContextWindowTokens.GetInt64());
                    writer.WriteNumber("max_prompt_tokens", limits.MaxPromptTokens.GetInt64());
                }

                writer.WriteEndObject();
                writer.WriteStartObject("supports");
                writer.WriteBoolean("tool_calls", supports?.ToolCalls ?? false);
                writer.WriteBoolean("parallel_tool_calls", supports?.ParallelToolCalls ?? false);
                writer.WriteBoolean("streaming", supports?.Streaming ?? false);
                if (supports?.ReasoningEffort is { Count: > 0 } efforts)
                {
                    writer.WriteStartArray("reasoning_effort");
                    foreach (string effort in efforts)
                    {
                        writer.WriteStringValue(effort);
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private sealed class M365FixedBearer(Uri endpoint, string token) : IUpstreamBearerSource
    {
        public string? CurrentToken => token;

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(endpoint, token, DateTimeOffset.UtcNow.AddHours(1), UpstreamHeaderProfile.M365));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<UpstreamBearer?>(null);
    }
}
