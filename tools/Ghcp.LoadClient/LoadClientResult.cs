using System.Text.Json;

namespace Ghcp.LoadClient;

public sealed record LoadClientResult(
    string Target,
    string Url,
    int Concurrency,
    int WarmupRequests,
    int MeasuredRequests,
    int Errors,
    string? ErrorSample,
    double ElapsedMs,
    double RequestsPerSecond,
    double MinUs,
    double MeanUs,
    double P50Us,
    double P99Us,
    double MaxUs,
    double[] SamplesUs)
{
    public void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schema_version", 1);
        writer.WriteString("target", Target);
        writer.WriteString("url", Url);
        writer.WriteNumber("concurrency", Concurrency);
        writer.WriteNumber("warmup_requests", WarmupRequests);
        writer.WriteNumber("measured_requests", MeasuredRequests);
        writer.WriteNumber("errors", Errors);
        writer.WriteString("error_sample", ErrorSample);
        writer.WriteNumber("elapsed_ms", Math.Round(ElapsedMs, 3));
        writer.WriteNumber("requests_per_second", Math.Round(RequestsPerSecond, 3));
        writer.WriteStartObject("latency_us");
        writer.WriteString("percentile", "nearest-rank");
        writer.WriteNumber("min", Math.Round(MinUs, 3));
        writer.WriteNumber("mean", Math.Round(MeanUs, 3));
        writer.WriteNumber("p50", Math.Round(P50Us, 3));
        writer.WriteNumber("p99", Math.Round(P99Us, 3));
        writer.WriteNumber("max", Math.Round(MaxUs, 3));
        writer.WriteEndObject();
        // Raw per-request samples: `bench compare` bootstraps over them, so they travel with the result.
        writer.WriteStartArray("samples_us");

        foreach (double sample in SamplesUs)
        {
            writer.WriteNumberValue(Math.Round(sample, 3));
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
