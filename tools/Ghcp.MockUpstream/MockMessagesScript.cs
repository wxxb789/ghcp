using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.MockUpstream;

/// <summary>
/// The `--messages-script` mode of the capture mock. It answers `POST /v1/messages` and
/// `POST /v1/messages/count_tokens` from a committed script, records every request it serves through
/// <see cref="MockCaptureWriter"/>, and treats every other request as unlisted (404, recorded with
/// `served: false`) except the single `GET /` reachability probe, which is answered and counted but
/// never recorded in the JSONL.
/// </summary>
public sealed class MockMessagesScript
{
    public const string RootPath = "/";

    /// <summary>Scripted tool inputs name scratch files through this token; the driver substitutes the run's project root.</summary>
    public const string ProjectPlaceholder = "@PROJECT@";

    /// <summary>The run-time project root the capture driver exports for <see cref="ProjectPlaceholder"/>.</summary>
    public const string ProjectRootVariable = "GHCP_MOCK_PROJECT_ROOT";

    private static long _messageCounter;
    private static long _toolUseCounter;

    private readonly ConcurrentDictionary<string, int> _turnCounts = new(StringComparer.Ordinal);
    private readonly List<ScriptedPrompt> _prompts;
    private readonly ScriptedTurn _generic;
    private readonly int _countTokenEstimate;
    private readonly string? _projectRoot = Environment.GetEnvironmentVariable(ProjectRootVariable);

    private MockMessagesScript(List<ScriptedPrompt> prompts, ScriptedTurn generic, int countTokenEstimate)
    {
        _prompts = prompts;
        _generic = generic;
        _countTokenEstimate = countTokenEstimate;
    }

    /// <summary>
    /// The listed requests: the root probe `GET /` or `HEAD /` whose raw target is exactly `/` and whose query
    /// string is absent (blocker decision (a), extended by the 2026-12-24 operator decision for the CLI's
    /// `HEAD /` probe), and `POST` to the two Messages paths. `rawTarget` is required because Kestrel removes
    /// dot-segments before `Path.Value`: `GET /./` and `HEAD /x/..` arrive as `/` and are still unlisted. The
    /// comparison is ordinal and case-sensitive by design; an unlisted request aborts the capture.
    /// </summary>
    public static bool Serves(string method, string path, string rawTarget, bool hasQuery) =>
        ((string.Equals(method, "GET", StringComparison.Ordinal) || string.Equals(method, "HEAD", StringComparison.Ordinal))
            && string.Equals(path, RootPath, StringComparison.Ordinal)
            && string.Equals(rawTarget, RootPath, StringComparison.Ordinal)
            && !hasQuery)
        || (string.Equals(method, "POST", StringComparison.Ordinal)
            && (string.Equals(path, MockEndpointMap.MessagesPath, StringComparison.Ordinal)
                || string.Equals(path, MockEndpointMap.CountTokensPath, StringComparison.Ordinal)));

    public static MockMessagesScript Load(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.Number
            || schema.GetInt32() != 1)
        {
            throw new InvalidDataException($"{path}: response script schema must be 1");
        }

        var prompts = new List<ScriptedPrompt>();
        foreach (JsonElement entry in root.GetProperty("prompts").EnumerateArray())
        {
            string prompt = entry.GetProperty("prompt").GetString()
                ?? throw new InvalidDataException($"{path}: a scripted prompt needs a prompt string");
            List<ScriptedTurn> turns = entry.GetProperty("turns").EnumerateArray()
                .Select(turn => ReadTurn(path, turn)).ToList();
            if (turns.Count == 0)
            {
                throw new InvalidDataException($"{path}: prompt \"{prompt}\" has no turns");
            }

            prompts.Add(new ScriptedPrompt(prompt, turns));
        }

        int countTokens = root.TryGetProperty("countTokens", out JsonElement estimate) && estimate.ValueKind == JsonValueKind.Number
            ? estimate.GetInt32()
            : 1024;

        return new MockMessagesScript(prompts, ReadTurn(path, root.GetProperty("generic")), countTokens);
    }

    /// <summary>Terminal pipeline handler for the script mode; registered before the endpoint map.</summary>
    public static async Task ServeAsync(HttpContext context, Func<Task> next)
    {
        MockMessagesScript script = context.RequestServices.GetRequiredService<MockMessagesScript>();
        var capture = context.RequestServices.GetRequiredService<MockCaptureWriter>();
        var ignored = context.RequestServices.GetRequiredService<MockIgnoredWriter>();

        string method = context.Request.Method;
        string path = context.Request.Path.Value ?? "";
        string rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
        bool hasQuery = context.Request.QueryString.HasValue;

        if (!Serves(method, path, rawTarget, hasQuery))
        {
            // Record the request line as sent: Kestrel would otherwise hide dot-segments inside Path.Value.
            capture.AppendUnlisted(
                method,
                String.IsNullOrEmpty(rawTarget) ? (hasQuery ? path + context.Request.QueryString.Value : path) : rawTarget);
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!string.Equals(method, "POST", StringComparison.Ordinal))
        {
            ignored.Record(method);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/plain; charset=utf-8";
            return;
        }

        byte[] body = await ReadBodyAsync(context);
        capture.AppendServed(method, path, body);

        if (string.Equals(path, MockEndpointMap.CountTokensPath, StringComparison.Ordinal))
        {
            await script.WriteCountTokensAsync(context);
            return;
        }

        await script.WriteMessagesAsync(context, body);
    }

    public async Task WriteCountTokensAsync(HttpContext context)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("input_tokens", _countTokenEstimate);
            writer.WriteEndObject();
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }

    public async Task WriteMessagesAsync(HttpContext context, byte[] body)
    {
        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            document?.Dispose();
            document = null;
        }

        if (document is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(
                Encoding.UTF8.GetBytes(
                    """{"type":"error","error":{"type":"invalid_request_error","message":"the capture mock needs a JSON request body"}}"""),
                context.RequestAborted);
            return;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            string model = root.TryGetProperty("model", out JsonElement modelProperty)
                && modelProperty.ValueKind == JsonValueKind.String
                ? modelProperty.GetString() ?? ""
                : "";
            bool stream = root.TryGetProperty("stream", out JsonElement streamProperty)
                && streamProperty.ValueKind == JsonValueKind.True;
            ScriptedTurn turn = Select(root);

            if (stream)
            {
                await WriteStreamAsync(context, model, turn);
            }
            else
            {
                await WriteMessageAsync(context, model, turn);
            }
        }
    }

    private ScriptedTurn Select(JsonElement root)
    {
        string? prompt = FirstUserText(root);
        if (prompt is null)
        {
            return _generic;
        }

        ScriptedPrompt? scripted = _prompts.FirstOrDefault(entry => string.Equals(entry.Prompt, prompt, StringComparison.Ordinal))
            ?? _prompts.FirstOrDefault(entry => prompt.Contains(entry.Prompt, StringComparison.Ordinal));
        if (scripted is null)
        {
            return _generic;
        }

        int index = _turnCounts.AddOrUpdate(scripted.Prompt, 0, static (_, current) => current + 1);
        return scripted.Turns[Math.Min(index, scripted.Turns.Count - 1)];
    }

    /// <summary>The first user turn's text: a string payload, or the concatenated text blocks of an array payload.</summary>
    private static string? FirstUserText(JsonElement root)
    {
        if (!root.TryGetProperty("messages", out JsonElement messages) || messages.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement message in messages.EnumerateArray())
        {
            if (!message.TryGetProperty("role", out JsonElement role) || role.ValueKind != JsonValueKind.String
                || !string.Equals(role.GetString(), "user", StringComparison.Ordinal))
            {
                continue;
            }

            if (!message.TryGetProperty("content", out JsonElement content))
            {
                return null;
            }

            if (content.ValueKind == JsonValueKind.String)
            {
                return content.GetString();
            }

            if (content.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var text = new StringBuilder();
            foreach (JsonElement block in content.EnumerateArray())
            {
                if (block.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
                    && string.Equals(type.GetString(), "text", StringComparison.Ordinal)
                    && block.TryGetProperty("text", out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    text.Append(value.GetString());
                }
            }

            return text.ToString();
        }

        return null;
    }

    private async Task WriteMessageAsync(HttpContext context, string model, ScriptedTurn turn)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", NextMessageId());
            writer.WriteString("type", "message");
            writer.WriteString("role", "assistant");
            writer.WriteString("model", model);
            writer.WriteStartArray("content");
            foreach (JsonElement block in turn.Blocks)
            {
                WriteBlock(writer, block);
            }

            writer.WriteEndArray();
            writer.WriteString("stop_reason", turn.StopReason);
            writer.WriteNull("stop_sequence");
            WriteUsage(writer, outputTokens: 16);
            writer.WriteEndObject();
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
    }

    private void WriteBlock(Utf8JsonWriter writer, JsonElement block)
    {
        string type = BlockType(block);
        writer.WriteStartObject();
        writer.WriteString("type", type);
        switch (type)
        {
            case "text":
                writer.WriteString("text", block.GetProperty("text").GetString());
                break;
            case "tool_use":
                writer.WriteString("id", NextToolUseId());
                writer.WriteString("name", block.GetProperty("name").GetString());
                writer.WritePropertyName("input");
                writer.WriteRawValue(InputJson(block));
                break;
            default:
                throw new InvalidDataException("unsupported scripted block type: " + type);
        }

        writer.WriteEndObject();
    }

    private async Task WriteStreamAsync(HttpContext context, string model, ScriptedTurn turn)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";
        string messageId = NextMessageId();

        await WriteEventAsync(context, "message_start", writer =>
        {
            writer.WriteString("type", "message_start");
            writer.WriteStartObject("message");
            writer.WriteString("id", messageId);
            writer.WriteString("type", "message");
            writer.WriteString("role", "assistant");
            writer.WriteString("model", model);
            writer.WriteStartArray("content");
            writer.WriteEndArray();
            writer.WriteNull("stop_reason");
            writer.WriteNull("stop_sequence");
            WriteUsage(writer, outputTokens: 1);
            writer.WriteEndObject();
        });

        for (int index = 0; index < turn.Blocks.Count; index++)
        {
            int blockIndex = index;
            JsonElement block = turn.Blocks[index];
            string type = BlockType(block);

            await WriteEventAsync(context, "content_block_start", writer =>
            {
                writer.WriteString("type", "content_block_start");
                writer.WriteNumber("index", blockIndex);
                writer.WriteStartObject("content_block");
                writer.WriteString("type", type);
                if (string.Equals(type, "text", StringComparison.Ordinal))
                {
                    writer.WriteString("text", "");
                }
                else
                {
                    writer.WriteString("id", NextToolUseId());
                    writer.WriteString("name", block.GetProperty("name").GetString());
                    writer.WriteStartObject("input");
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            });

            await WriteEventAsync(context, "content_block_delta", writer =>
            {
                writer.WriteString("type", "content_block_delta");
                writer.WriteNumber("index", blockIndex);
                writer.WriteStartObject("delta");
                if (string.Equals(type, "text", StringComparison.Ordinal))
                {
                    writer.WriteString("type", "text_delta");
                    writer.WriteString("text", block.GetProperty("text").GetString());
                }
                else
                {
                    writer.WriteString("type", "input_json_delta");
                    writer.WriteString("partial_json", InputJson(block));
                }

                writer.WriteEndObject();
            });

            await WriteEventAsync(context, "content_block_stop", writer =>
            {
                writer.WriteString("type", "content_block_stop");
                writer.WriteNumber("index", blockIndex);
            });
        }

        await WriteEventAsync(context, "message_delta", writer =>
        {
            writer.WriteString("type", "message_delta");
            writer.WriteStartObject("delta");
            writer.WriteString("stop_reason", turn.StopReason);
            writer.WriteNull("stop_sequence");
            writer.WriteEndObject();
            WriteUsage(writer, outputTokens: 16);
        });

        await WriteEventAsync(context, "message_stop", writer => writer.WriteString("type", "message_stop"));
    }

    private static async Task WriteEventAsync(HttpContext context, string eventName, Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        var frame = new StringBuilder("event: ").Append(eventName).Append("\ndata: ")
            .Append(Encoding.UTF8.GetString(buffer.WrittenSpan)).Append("\n\n");
        await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(frame.ToString()), context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    private static void WriteUsage(Utf8JsonWriter writer, int outputTokens)
    {
        writer.WriteStartObject("usage");
        writer.WriteNumber("output_tokens", outputTokens);
        writer.WriteEndObject();
    }

    private static string BlockType(JsonElement block) =>
        block.GetProperty("type").GetString() ?? throw new InvalidDataException("a scripted block needs a type");

    private string InputJson(JsonElement block)
    {
        string raw = block.GetProperty("input").GetRawText();
        return _projectRoot is null ? raw : raw.Replace(ProjectPlaceholder, _projectRoot, StringComparison.Ordinal);
    }

    private static string NextMessageId() => "msg_mock_" + Interlocked.Increment(ref _messageCounter).ToString("D6");

    private static string NextToolUseId() => "toolu_mock_" + Interlocked.Increment(ref _toolUseCounter).ToString("D6");

    private static async Task<byte[]> ReadBodyAsync(HttpContext context)
    {
        using var stream = new MemoryStream();
        await context.Request.Body.CopyToAsync(stream, context.RequestAborted).ConfigureAwait(false);
        return stream.ToArray();
    }

    private static ScriptedTurn ReadTurn(string path, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("stopReason", out JsonElement stopReason) || stopReason.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("blocks", out JsonElement blocks) || blocks.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"{path}: a scripted turn needs stopReason and blocks");
        }

        return new ScriptedTurn(stopReason.GetString()!, blocks.EnumerateArray().Select(static block => block.Clone()).ToArray());
    }

    private sealed record ScriptedTurn(string StopReason, IReadOnlyList<JsonElement> Blocks);

    private sealed record ScriptedPrompt(string Prompt, IReadOnlyList<ScriptedTurn> Turns);
}
