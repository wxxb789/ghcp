using System.Text.Json;

namespace Ghcp.LoadClient;

public sealed record LoadClientResult(
    string Target,
    string Url,
    int Concurrency,
    int WarmupRequests,
    int MeasuredRequests,
    int Errors,
    int Timeouts,
    string? ErrorSample,
    double ElapsedMs,
    double RequestsPerSecond,
    double MinUs,
    double MeanUs,
    double P50Us,
    double P99Us,
    double MaxUs,
    double[] SamplesUs,
    double[] TtfbSamplesUs,
    double[] EventLatencySamplesUs,
    int Events)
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
        writer.WriteNumber("timeouts", Timeouts);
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
        // Raw per-request samples: `bench compare` and `bench macro` bootstrap over them.
        WriteArray(writer, "samples_us", SamplesUs);
        WriteSummary(writer, "ttfb_us", TtfbSamplesUs);
        WriteArray(writer, "ttfb_samples_us", TtfbSamplesUs);
        writer.WriteNumber("events", Events);
        WriteSummary(writer, "event_latency_us", EventLatencySamplesUs);
        WriteArray(writer, "event_latency_samples_us", EventLatencySamplesUs);
        writer.WriteEndObject();
    }

    private static void WriteArray(Utf8JsonWriter writer, string name, double[] values)
    {
        writer.WriteStartArray(name);
        foreach (double value in values)
        {
            writer.WriteNumberValue(Math.Round(value, 3));
        }

        writer.WriteEndArray();
    }

    private static void WriteSummary(Utf8JsonWriter writer, string name, double[] samples)
    {
        double[] sorted = [.. samples];
        Array.Sort(sorted);
        double mean = 0.0;
        foreach (double value in sorted)
        {
            mean += value;
        }

        writer.WriteStartObject(name);
        writer.WriteString("percentile", "nearest-rank");
        writer.WriteNumber("min", Math.Round(Percentile(sorted, 0.0), 3));
        writer.WriteNumber("mean", Math.Round(sorted.Length == 0 ? 0.0 : mean / sorted.Length, 3));
        writer.WriteNumber("p50", Math.Round(Percentile(sorted, 0.50), 3));
        writer.WriteNumber("p99", Math.Round(Percentile(sorted, 0.99), 3));
        writer.WriteNumber("max", Math.Round(Percentile(sorted, 1.0), 3));
        writer.WriteEndObject();
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0.0;
        }

        int rank = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Length - 1)];
    }
}
