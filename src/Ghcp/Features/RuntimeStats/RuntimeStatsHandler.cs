using System.Buffers;
using System.Text.Json;

namespace Ghcp.Features.RuntimeStats;

/// <summary>
/// Opt-in benchmark snapshot (performance.md M4): plain BCL GC and working-set counters, no
/// EventSource. The endpoint is mapped only when <c>--runtime-stats</c> is on and is loopback-only.
/// </summary>
public sealed class RuntimeStatsHandler
{
    public Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var buffer = new ArrayBufferWriter<byte>(160);

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema_version", 1);
            writer.WriteNumber("allocated_bytes", GC.GetTotalAllocatedBytes(precise: true));
            writer.WriteNumber("gen0", GC.CollectionCount(0));
            writer.WriteNumber("gen1", GC.CollectionCount(1));
            writer.WriteNumber("gen2", GC.CollectionCount(2));
            writer.WriteNumber("gc_pause_ms", (long)GC.GetTotalPauseDuration().TotalMilliseconds);
            writer.WriteNumber("working_set_bytes", Environment.WorkingSet);
            writer.WriteEndObject();
        }

        context.Response.ContentType = "application/json";
        return context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted).AsTask();
    }
}
