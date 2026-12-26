using System.Text;
using System.Text.Json;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    private static MockAccount? CopilotAccount(HttpContext context, MockControlState control) =>
        control.FindAccountByBearer(context.Request.Headers.Authorization.ToString());

    private static bool CopilotCredentialsValid(
        HttpContext context,
        MockControlState control,
        MockAccount? account) =>
        control.HasAccounts
            ? account is not null && control.IsCopilotTokenActive(account.CopilotToken)
            : MockCredentials.AcceptsCopilotRequest(context.Request, control.IsCopilotTokenActive);

    private static async Task<bool> TryWriteScriptAsync(
        HttpContext context,
        MockControlState control,
        string path,
        string? accountName = null)
    {
        MockScriptStep? step = accountName is not null
            ? control.TakeAccountScriptStep(accountName, path)
            : null;
        step ??= control.TakeScriptStep(path);
        if (step is null)
        {
            return false;
        }

        if (step.Gate is string gate)
        {
            await control.ScriptGate(gate).WaitAsync(context.RequestAborted);
        }

        if (step.Refuse && step.AfterBodyGate is null)
        {
            context.Abort();
            return true;
        }

        if (step.Headers is not null)
        {
            foreach ((string name, string value) in step.Headers)
            {
                context.Response.Headers[name] = value;
            }
        }

        if (step is { Status: StatusCodes.Status200OK, Body: null, AfterBodyGate: null })
        {
            return false;
        }

        context.Response.StatusCode = step.Status;
        byte[]? body = step.Body is not null ? Encoding.UTF8.GetBytes(step.Body)
            : step.Status >= 400 ? UpstreamErrorBody : null;
        if (body is not null)
        {
            context.Response.ContentType ??= "application/json";
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        }

        if (step.AfterBodyGate is string afterBodyGate)
        {
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await control.ScriptGate(afterBodyGate).WaitAsync(context.RequestAborted);
            if (step.Refuse)
            {
                context.Abort();
            }
        }

        return true;
    }

    private static void ApplyScriptControl(JsonElement root, MockControlState control)
    {
        if (root.TryGetProperty("scripts", out JsonElement scriptsElement))
        {
            var scripts = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal);
            foreach (JsonProperty path in scriptsElement.EnumerateObject())
            {
                scripts[path.Name] = path.Value.EnumerateArray().Select(ReadScriptStep).ToArray();
            }

            control.SetScripts(scripts);
        }

        if (root.TryGetProperty("accountScripts", out JsonElement accountScriptsElement))
        {
            var accountScripts =
                new Dictionary<string, IReadOnlyDictionary<string, MockScriptStep[]>>(StringComparer.Ordinal);
            foreach (JsonProperty account in accountScriptsElement.EnumerateObject())
            {
                var paths = new Dictionary<string, MockScriptStep[]>(StringComparer.Ordinal);
                foreach (JsonProperty path in account.Value.EnumerateObject())
                {
                    paths[path.Name] = path.Value.EnumerateArray().Select(ReadScriptStep).ToArray();
                }

                accountScripts[account.Name] = paths;
            }

            control.SetAccountScripts(accountScripts);
        }

        if (root.TryGetProperty("releaseGates", out JsonElement releases))
        {
            foreach (JsonElement gate in releases.EnumerateArray())
            {
                control.ScriptGate(gate.GetString()!).Release();
            }
        }
    }

    private static MockScriptStep ReadScriptStep(JsonElement step)
    {
        Dictionary<string, string>? headers = step.TryGetProperty("headers", out JsonElement headerObject)
            ? headerObject.EnumerateObject().ToDictionary(
                static property => property.Name,
                static property => property.Value.GetString()!,
                StringComparer.OrdinalIgnoreCase)
            : null;

        string? body = step.TryGetProperty("body", out JsonElement bodyValue)
            ? bodyValue.ValueKind == JsonValueKind.String ? bodyValue.GetString() : bodyValue.GetRawText()
            : null;

        return new MockScriptStep(
            Status: step.TryGetProperty("status", out JsonElement status) ? status.GetInt32() : StatusCodes.Status200OK,
            Headers: headers,
            Body: body,
            Gate: step.TryGetProperty("gate", out JsonElement gate) ? gate.GetString() : null,
            AfterBodyGate: step.TryGetProperty("afterBodyGate", out JsonElement afterBodyGate) ? afterBodyGate.GetString() : null,
            Refuse: step.TryGetProperty("refuse", out JsonElement refuse) && refuse.GetBoolean());
    }

    private static bool IsStreaming(byte[] body) => IsStreaming(body, readChatModel: false, out _);

    private static bool IsStreaming(byte[] body, bool readChatModel, out bool s5Model)
    {
        var reader = new Utf8JsonReader(body);
        s5Model = false;

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        bool streaming = false;
        bool streamRead = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("stream"u8))
            {
                streaming = reader.Read() && reader.TokenType == JsonTokenType.True;
                streamRead = true;
                if (!streaming || !readChatModel)
                {
                    return streaming;
                }
            }
            else if (readChatModel && reader.ValueTextEquals("model"u8))
            {
                s5Model = reader.Read() && reader.TokenType == JsonTokenType.String
                    && reader.ValueTextEquals("claude-sonnet-5"u8);
                readChatModel = false;
                if (streamRead)
                {
                    return streaming;
                }
            }
            else
            {
                reader.Read();
            }

            reader.Skip();
        }

        return streaming;
    }

    /// <summary>
    /// Reads `stream` and whether the request targets one of the two translated-cell fixture models:
    /// both Messages -> Responses smoke cases need the S6 frame set, exactly as S5 keys off its model.
    /// </summary>
    private static bool IsStreaming(byte[] body, out bool s6Model)
    {
        var reader = new Utf8JsonReader(body);
        s6Model = false;

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        bool streaming = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("stream"u8))
            {
                streaming = reader.Read() && reader.TokenType == JsonTokenType.True;
                continue;
            }

            if (reader.ValueTextEquals("model"u8))
            {
                s6Model = reader.Read()
                    && reader.TokenType == JsonTokenType.String
                    && (reader.ValueTextEquals("mock-responses-only"u8)
                        || reader.ValueTextEquals("mock-chat-responses"u8));
                continue;
            }

            reader.Read();
            reader.Skip();
        }

        return streaming;
    }
}
