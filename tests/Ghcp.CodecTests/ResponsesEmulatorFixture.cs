using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

internal static class ResponsesEmulatorFixture
{
    internal const string TokenCatalogJson =
        """{"data":[{"id":"gpt-4.1","supported_endpoints":["/chat/completions","/responses"],"capabilities":{"supports":{},"limits":{}}},{"id":"claude-sonnet-5","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{},"tokenizer":"cl100k_base"}},{"id":"mock-responses-only","supported_endpoints":["/responses"],"capabilities":{"supports":{},"limits":{},"tokenizer":"mock_unknown"}},{"id":"legacy-p50k","supported_endpoints":["/responses"],"capabilities":{"supports":{},"limits":{},"tokenizer":"p50k_base"}},{"id":"legacy-r50k","supported_endpoints":["/responses"],"capabilities":{"supports":{},"limits":{},"tokenizer":"r50k_base"}},{"id":"chat-only-token","supported_endpoints":["/chat/completions"],"capabilities":{"supports":{},"limits":{},"tokenizer":"cl100k_base"}}]}""";

    internal static readonly DateTimeOffset Start = new(2026, 4, 2, 0, 0, 0, TimeSpan.Zero);

    internal static string FixtureDirectory(string name) =>
        Path.Combine(CrossWireFallbackEvidence.RepositoryRoot(), "tests", "Ghcp.CodecTests", "Fixtures", name);

    internal static string FixturePath(string name) => FixtureDirectory("ResponsesEmulator") + Path.DirectorySeparatorChar + name;

    internal static async Task<JsonDocument> ReadJsonAsync(string path, CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));

    internal static ResponsesEmulatorState CreateState(
        TimeProvider? clock = null,
        int ttlSeconds = ResponsesEmulatorState.DefaultTtlSeconds,
        int maxTotalEntries = ResponsesEmulatorState.DefaultMaxTotalEntries,
        TimeSpan? sweepInterval = null) =>
        new(new ResponsesEmulatorSettings(
            Enabled: true,
            TtlSeconds: ttlSeconds,
            MaxTotalEntries: maxTotalEntries,
            SweepInterval: sweepInterval,
            TimeProvider: clock ?? new FakeTimeProvider(Start)));

    internal static void Seed(ResponsesEmulatorState state, JsonElement? seed)
    {
        if (seed is null || seed.Value.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        JsonElement root = seed.Value;
        if (root.TryGetProperty("conversations", out JsonElement conversations))
        {
            foreach (JsonElement item in conversations.EnumerateArray())
            {
                state.SetConversation(ParseObject(item));
            }
        }

        if (root.TryGetProperty("responses", out JsonElement responses))
        {
            foreach (JsonElement item in responses.EnumerateArray())
            {
                state.SetResponse(ParseObject(item));
            }
        }

        if (root.TryGetProperty("conversationHeads", out JsonElement heads))
        {
            foreach (JsonElement item in heads.EnumerateArray())
            {
                state.SetConversationHead(item[0].GetString()!, item[1].GetString()!);
            }
        }

        if (root.TryGetProperty("inputItems", out JsonElement inputItems))
        {
            foreach (JsonElement entry in inputItems.EnumerateArray())
            {
                state.SetInputItems(entry.GetProperty("responseId").GetString()!, ParseArray(entry.GetProperty("items")));
            }
        }
    }

    internal static JsonObject ParseObject(JsonElement element) =>
        (JsonObject)JsonNode.Parse(element.GetRawText())!;

    internal static JsonArray ParseArray(JsonElement element) =>
        (JsonArray)JsonNode.Parse(element.GetRawText())!;

    internal static JsonRewriteNode Root(JsonElement payload) =>
        JsonRewriteNode.FromEncoded(Encoding.UTF8.GetBytes(payload.GetRawText()));

    internal static JsonObject ErrorBody(ProxyErrorException exception)
    {
        ProxyError error = exception.Error;
        var body = new JsonObject
        {
            ["message"] = error.Message,
            ["type"] = "invalid_request_error",
        };
        if (error.Param is not null)
        {
            body["param"] = error.Param;
        }

        if (error.Code is not null)
        {
            body["code"] = error.Code;
        }

        return body;
    }

    internal static string Canonical(JsonNode? node)
    {
        var builder = new StringBuilder();
        var conversations = new Dictionary<string, string>(StringComparer.Ordinal);
        AppendNode(node, builder, conversations);
        return builder.ToString();
    }

    private static void AppendNode(JsonNode? node, StringBuilder builder, Dictionary<string, string> conversations)
    {
        if (node is null)
        {
            builder.Append("null");
            return;
        }

        if (node is JsonObject obj)
        {
            builder.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, JsonNode?> property in obj.OrderBy(static item => item.Key, StringComparer.Ordinal))
            {
                if (!first)
                {
                    builder.Append(',');
                }

                first = false;
                builder.Append(JsonEncodedText.Encode(property.Key).ToString()).Append(':');
                AppendNode(property.Value, builder, conversations);
            }

            builder.Append('}');
            return;
        }

        if (node is JsonArray array)
        {
            builder.Append('[');
            bool firstItem = true;
            foreach (JsonNode? item in array)
            {
                if (!firstItem)
                {
                    builder.Append(',');
                }

                firstItem = false;
                AppendNode(item, builder, conversations);
            }

            builder.Append(']');
            return;
        }

        if (node is not JsonValue value)
        {
            builder.Append("null");
            return;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                string text = value.GetValue<string>();
                if (IsGeneratedConversationId(text))
                {
                    if (!conversations.TryGetValue(text, out string? normalized))
                    {
                        normalized = $"conv_<generated-{conversations.Count}>";
                        conversations[text] = normalized;
                    }

                    text = normalized;
                }

                builder.Append('"').Append(JsonEncodedText.Encode(text)).Append('"');
                break;
            case JsonValueKind.Number:
                double number = double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
                builder.Append(number == 0 ? "0" : number.ToString("R", CultureInfo.InvariantCulture));
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            default:
                builder.Append("null");
                break;
        }
    }

    internal static bool IsGeneratedConversationId(string? id)
    {
        if (id is not { Length: 37 } || !id.StartsWith("conv_", StringComparison.Ordinal))
        {
            return false;
        }

        for (int index = 5; index < id.Length; index++)
        {
            char character = id[index];
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    internal static async Task<ModelCatalog> CreateCatalogAsync(CancellationToken ct)
    {
        string catalogJson = TokenCatalogJson;
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(catalogJson, Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalog(
            new UpstreamDispatcher(new CatalogHttpClientFactory(handler), CopilotHeaders.FallbackEditorVersion),
            new CatalogBearerSource());
        await catalog.InitializeAsync(ct);
        return catalog;
    }
}
