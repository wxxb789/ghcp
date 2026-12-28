using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.OpenAiResponsesProtocol;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ResponsesEmulator;

/// <summary>The emulator resource seam: local retrieve, input_items listing, delete and input_tokens.</summary>
public static class ResponsesEmulatorResources
{
    public static byte[] Retrieve(ResponsesEmulatorState state, string responseId)
    {
        JsonObject response = ResponsesEmulatorRequests.GetStoredResponseOrThrow(state, responseId);
        return ResponsesEmulatorJson.Serialize(response);
    }

    public static byte[] ListInputItems(
        ResponsesEmulatorState state,
        string responseId,
        string? after,
        int? limit,
        string? order)
    {
        JsonArray stored = state.GetInputItems(responseId)
            ?? throw ResponsesEmulatorErrors.NotFound($"No response input items found for id '{responseId}'.");
        var ordered = new List<JsonNode?>(stored.Count);
        foreach (JsonNode? item in stored)
        {
            ordered.Add(item?.DeepClone());
        }

        if (order == "desc")
        {
            ordered.Reverse();
        }

        if (!string.IsNullOrEmpty(after))
        {
            int index = ordered.FindIndex(item => string.Equals(GetInputItemId(item), after, StringComparison.Ordinal));
            if (index < 0)
            {
                return EmptyList();
            }

            ordered = ordered.GetRange(index + 1, ordered.Count - index - 1);
        }

        int take = limit is { } count ? Math.Min(count, ordered.Count) : ordered.Count;
        var data = new JsonArray();
        for (int index = 0; index < take; index++)
        {
            ResponsesEmulatorJson.Add(data, ordered[index]?.DeepClone());
        }

        string? firstId = ordered.Count == 0 || take == 0 ? null : GetInputItemId(ordered[0]);
        string? lastId = take == 0 ? null : GetInputItemId(ordered[take - 1]);
        var envelope = new JsonObject
        {
            ["object"] = "list",
            ["data"] = data,
        };
        SetNullableString(envelope, "first_id", firstId);
        SetNullableString(envelope, "last_id", lastId);
        envelope["has_more"] = take < ordered.Count;
        return ResponsesEmulatorJson.Serialize(envelope);
    }

    public static byte[] Delete(ResponsesEmulatorState state, string responseId)
    {
        _ = ResponsesEmulatorRequests.GetStoredResponseOrThrow(state, responseId);
        JsonObject result = state.DeleteResponse(responseId);
        return ResponsesEmulatorJson.Serialize(result);
    }

    public static byte[] InputTokens(
        ResponsesEmulatorState state,
        OpenAiResponsesRequestFacts facts,
        ModelCatalogCache catalog)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(catalog);
        string modelId = facts.Model ?? string.Empty;
        CopilotModel model = catalog.FindById(modelId)
            ?? throw ResponsesEmulatorErrors.InvalidRequest(
                "The selected model could not be resolved.",
                "model");
        JsonArray effective = ResponsesEmulatorRequests.ResolveEffectiveInputItemsForInputTokens(facts.Root, state);
        int inputTokens = ResponsesEmulatorTokenCounter.Count(effective, model.Capabilities?.TokenizerName);
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("object", "response.input_tokens");
            writer.WriteNumber("input_tokens", inputTokens);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] EmptyList()
    {
        var buffer = new ArrayBufferWriter<byte>(96);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("object", "list");
            writer.WriteStartArray("data");
            writer.WriteEndArray();
            writer.WriteNull("first_id");
            writer.WriteNull("last_id");
            writer.WriteBoolean("has_more", false);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static string? GetInputItemId(JsonNode? item)
    {
        if (item is not JsonObject obj)
        {
            return null;
        }

        if (ResponsesEmulatorJson.TryGetString(obj["id"], out string? id))
        {
            return id;
        }

        return ResponsesEmulatorJson.TryGetString(obj["call_id"], out string? callId) ? callId : null;
    }

    private static void SetNullableString(JsonObject obj, string property, string? value)
    {
        obj[property] = value is null ? null : JsonValue.Create(value);
    }
}
