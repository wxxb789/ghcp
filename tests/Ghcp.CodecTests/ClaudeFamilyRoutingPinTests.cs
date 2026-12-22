using System.Text.Json;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;

namespace Ghcp.CodecTests;

public sealed class ClaudeFamilyRoutingPinTests
{
    private static string OraclePath => Path.Combine(FixtureJson.FixtureDirectory("ModelResolution"), "claude-family.oracle.json");

    public static IEnumerable<int> RoutingRowIndices()
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        JsonElement rows = document.RootElement.GetProperty("rows");
        for (int index = 0; index < rows.GetArrayLength(); index++)
        {
            yield return index;
        }
    }

    [Test, MethodDataSource(nameof(RoutingRowIndices)), Timeout(10_000)]
    public async Task RoutingMatchesGhcpRouteExpectation(int rowIndex, CancellationToken ct)
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        JsonElement row = document.RootElement.GetProperty("rows")[rowIndex];
        string catalogName = row.GetProperty("catalog").GetString()!;
        string id = row.GetProperty("id").GetString()!;
        string ghcProxyPath = row.GetProperty("ghcProxyPath").GetString()!;
        string ghcProxyModel = row.GetProperty("ghcProxyModel").GetString()!;
        string[] deltas = row.GetProperty("deltas").EnumerateArray()
            .Select(static item => item.GetString()!)
            .ToArray();
        ModelResolver resolver = await ClaudeFamilyResolutionTests.CreateResolverAsync(
            document.RootElement,
            catalogName,
            row.GetProperty("env"),
            ct);
        ModelResolutionResult resolution = resolver.Resolve(id, ModelResolutionScope.Messages);
        WireSelection selection = WireSelector.Select(
            ClientProtocol.AnthropicMessages,
            new RequestFacts(),
            new ModelProfile(resolution.Model, resolution.Reason));

        bool familyNative = deltas.Contains("messages-family-native", StringComparer.Ordinal);
        UpstreamWire expectedWire = ghcProxyPath switch
        {
            "/v1/messages" => UpstreamWire.CopilotMessages,
            "/chat/completions" => familyNative ? UpstreamWire.CopilotMessages : UpstreamWire.CopilotChat,
            _ => throw new InvalidDataException($"Unexpected family oracle wire {ghcProxyPath}"),
        };
        await Assert.That(selection.Decision.Wire).IsEqualTo(expectedWire).Because($"{catalogName} {id}");
        await Assert.That(selection.Decision.Tier)
            .IsEqualTo(expectedWire == UpstreamWire.CopilotMessages ? PassthroughTier.PassthroughPatched : PassthroughTier.Translated);
        await Assert.That(selection.Rejection).IsNull();
        await Assert.That(resolution.ResolvedModel).IsEqualTo(ghcProxyModel).Because($"{catalogName} {id} upstream model");
        await Assert.That(deltas.Length).IsEqualTo(familyNative ? 1 : 0);

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EveryNativeRowUsingChatPathCarriesFamilyNativeDelta(CancellationToken ct)
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        int nativeFamilyRows = 0;
        foreach (JsonElement row in document.RootElement.GetProperty("rows").EnumerateArray())
        {
            string[] deltas = row.GetProperty("deltas").EnumerateArray()
                .Select(static item => item.GetString()!)
                .ToArray();
            if (deltas.Contains("messages-family-native", StringComparer.Ordinal))
            {
                await Assert.That(row.GetProperty("ghcProxyPath").GetString()).IsEqualTo("/chat/completions");
                nativeFamilyRows++;
            }
        }

        await Assert.That(nativeFamilyRows).IsEqualTo(16);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RoutingPinCoversThirtyFourIdCatalogRows(CancellationToken ct)
    {
        List<int> rows = RoutingRowIndices().ToList();
        await Assert.That(rows.Count).IsGreaterThanOrEqualTo(34);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
