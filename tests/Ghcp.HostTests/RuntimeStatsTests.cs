using System.Net;
using System.Text.Json;
using Ghcp.Features.RuntimeStats;

namespace Ghcp.HostTests;

public sealed class RuntimeStatsTests
{
    [Test, Timeout(10_000)]
    public async Task DisabledEndpointIsNotFound(CancellationToken ct)
    {
        await using var app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await app.Client.GetAsync(RuntimeStatsEndpoint.Path, ct);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test, Timeout(10_000)]
    public async Task EnabledEndpointReportsMonotonicBclCounters(CancellationToken ct)
    {
        await using var app = await HostFixture.StartAsync(runtimeStats: true);
        _ = GC.GetTotalAllocatedBytes();
        long first = GC.GetTotalAllocatedBytes(precise: true);
        using HttpResponseMessage firstResponse = await app.Client.GetAsync(RuntimeStatsEndpoint.Path, ct);
        await Assert.That(firstResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(firstResponse.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");

        using JsonDocument firstDocument = JsonDocument.Parse(await firstResponse.Content.ReadAsStringAsync(ct));
        JsonElement firstRoot = firstDocument.RootElement;
        await Assert.That(firstRoot.GetProperty("schema_version").GetInt32()).IsEqualTo(1);
        long allocatedFirst = firstRoot.GetProperty("allocated_bytes").GetInt64();
        await Assert.That(allocatedFirst).IsGreaterThanOrEqualTo(first);
        await Assert.That(firstRoot.GetProperty("gen0").GetInt32()).IsGreaterThanOrEqualTo(0);
        await Assert.That(firstRoot.GetProperty("gen1").GetInt32()).IsGreaterThanOrEqualTo(0);
        await Assert.That(firstRoot.GetProperty("gen2").GetInt32()).IsGreaterThanOrEqualTo(0);
        await Assert.That(firstRoot.GetProperty("gc_pause_ms").GetDouble()).IsGreaterThanOrEqualTo(0.0);
        await Assert.That(firstRoot.GetProperty("working_set_bytes").GetInt64()).IsGreaterThan(0);

        byte[] garbage = new byte[256 * 1024];
        GC.KeepAlive(garbage);
        using HttpResponseMessage secondResponse = await app.Client.GetAsync(RuntimeStatsEndpoint.Path, ct);
        using JsonDocument secondDocument = JsonDocument.Parse(await secondResponse.Content.ReadAsStringAsync(ct));
        await Assert.That(secondDocument.RootElement.GetProperty("allocated_bytes").GetInt64())
            .IsGreaterThan(allocatedFirst);
    }
}
