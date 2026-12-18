using System.Text.Json;
using Ghcp.Features.GenerativePipeline;
using Ghcp.Features.ModelResolution;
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
            string catalog = rows[index].GetProperty("catalog").GetString()!;
            if (catalog is "A" or "B")
            {
                yield return index;
            }
        }
    }

    [Test, MethodDataSource(nameof(RoutingRowIndices)), Timeout(10_000)]
    public async Task RoutingMatchesGhcpRouteExpectation(int rowIndex, CancellationToken ct)
    {
        using JsonDocument document = FixtureJson.ReadDocument(OraclePath);
        JsonElement row = document.RootElement.GetProperty("rows")[rowIndex];
        string catalogName = row.GetProperty("catalog").GetString()!;
        string id = row.GetProperty("id").GetString()!;
        string expectedRoute = row.GetProperty("ghcpRoute").GetString()!;
        ModelResolver resolver = await ClaudeFamilyResolutionTests.CreateResolverAsync(
            document.RootElement,
            catalogName,
            row.GetProperty("env"),
            ct);
        ModelResolutionResult resolution = resolver.Resolve(id, ModelResolutionScope.Messages);
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [UpstreamWire.CopilotMessages],
            new RequestFacts(),
            resolution);

        if (expectedRoute == "native")
        {
            await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.PassthroughPatched).Because($"{catalogName} {id}");
            await Assert.That(decision.Wire).IsEqualTo(UpstreamWire.CopilotMessages).Because($"{catalogName} {id}");
            await Assert.That(decision.Rejection).IsNull().Because($"{catalogName} {id}");
        }
        else
        {
            await Assert.That(expectedRoute).IsEqualTo("pending-400");
            await Assert.That(decision.Tier).IsEqualTo(PassthroughTier.Translated).Because($"{catalogName} {id}");
            await Assert.That(decision.Rejection).IsNotNull().Because($"{catalogName} {id}");
            await Assert.That(decision.Rejection!.HttpStatus).IsEqualTo(400).Because($"{catalogName} {id}");
            await Assert.That(decision.Rejection.Param).IsEqualTo("model").Because($"{catalogName} {id}");
        }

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
