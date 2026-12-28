using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.ResponsesEmulator;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private sealed record ResponsesEmulatorAttempt(
        ResponsesEmulatorState State,
        ResponsesEmulatorPreparedRequest Prepared);

    private sealed record ResponsesEmulatorPlanContext(
        ResponsesEmulatorState State,
        ResponsesResponseDecoration Decoration,
        bool ShouldStore,
        JsonArray EffectiveInput);

    private static ResponsesEmulatorPlanContext? CreateEmulatorPlanContext(
        GenerationRequest request,
        string resolvedModel)
    {
        if (request.Emulator is not { } emulator)
        {
            return null;
        }

        ResponsesResponseDecoration decoration = emulator.Prepared.Decoration with { Model = resolvedModel };
        return new ResponsesEmulatorPlanContext(
            emulator.State,
            decoration,
            emulator.Prepared.ShouldStore,
            new JsonArray());
    }

    private static GenerationPlan AttachEmulatorEffectiveInput(
        GenerationRequest request,
        GenerationPlan plan,
        ReadOnlyMemory<byte> body)
    {
        if (plan.Emulator is not { } emulator)
        {
            return plan;
        }

        JsonArray effective = plan.Output == GenerationOutput.TranslatedResponsesEmulator
            ? ResponsesEmulatorRequests.ExtractNativeEffectiveInput(body)
            : ResponsesEmulatorRequests.ExtractBridgeEffectiveInput(
                request.Emulator?.Prepared.ExpandedInput ?? new JsonArray());
        return plan with { Emulator = emulator with { EffectiveInput = effective } };
    }

    private static void PersistEmulatorJson(
        ResponsesEmulatorPlanContext? emulator,
        JsonObject decoratedResponse)
    {
        if (emulator is null || !emulator.ShouldStore)
        {
            return;
        }

        ResponsesEmulatorRequests.Persist(emulator.State, decoratedResponse, emulator.EffectiveInput);
    }

    private static void PersistEmulatorBytes(
        ResponsesEmulatorPlanContext? emulator,
        byte[] decoratedResponseBytes)
    {
        if (emulator is null || !emulator.ShouldStore)
        {
            return;
        }

        try
        {
            if (JsonNode.Parse(
                    decoratedResponseBytes,
                    documentOptions: new JsonDocumentOptions { MaxDepth = 1024 }) is JsonObject response)
            {
                ResponsesEmulatorRequests.Persist(emulator.State, response, emulator.EffectiveInput);
            }
        }
        catch (JsonException)
        {
        }
    }
}
