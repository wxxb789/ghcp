using System.Text.Json;

namespace Ghcp.TestEgress;

/// <summary>
/// <c>$GHCP_TEST_EGRESS_DIR/&lt;assembly&gt;-&lt;pid&gt;.json</c> (the OS temp dir when unset). Utf8JsonWriter
/// only: no reflection, so this works under NativeAOT.
/// </summary>
public static class TestEgressReportWriter
{
    public const string DirectoryVariable = "GHCP_TEST_EGRESS_DIR";

    public static string Write(TestEgressReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var directory = ReportDirectory();
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, report.Assembly + "-" + Environment.ProcessId + ".json");

        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema_version", 1);
            writer.WriteString("assembly", report.Assembly);
            writer.WriteString("detector", report.Detector);
            writer.WriteString("self_check", report.SelfCheck);
            writer.WriteBoolean("blind", report.Blind);
            writer.WriteNumber("connects_total", report.ConnectsTotal);
            writer.WriteNumber("loopback_connects", report.LoopbackConnects);
            writer.WriteNumber("dns_lookups", report.DnsLookups);
            writer.WriteNumber("pending_connects", report.PendingConnects);
            writer.WriteStartArray("violations");

            foreach (var violation in report.Violations)
            {
                writer.WriteStartObject();
                writer.WriteString("test", violation.Test);
                writer.WriteString("kind", KindName(violation.Kind));
                WriteNullableString(writer, "transport", violation.Transport);
                WriteNullableString(writer, "address", violation.Address);
                writer.WriteNumber("port", violation.Port);
                WriteNullableString(writer, "name", violation.Name);
                WriteNullableString(writer, "error", violation.Error);
                writer.WriteNumber("elapsed_ms", violation.ElapsedMs);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("sealViolations");

            foreach (var violation in report.SealViolations)
            {
                writer.WriteStartObject();
                writer.WriteString("test", violation.Test);
                writer.WriteString("address", violation.Address);
                writer.WriteBoolean("completed", violation.Completed);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("printed");

            foreach (var line in report.Printed)
            {
                writer.WriteStringValue(line);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.Flush();
        }

        return path;
    }

    public static string ReportDirectory()
    {
        var configured = Environment.GetEnvironmentVariable(DirectoryVariable);

        return string.IsNullOrWhiteSpace(configured) ? Path.GetTempPath() : configured;
    }

    public static string KindName(EgressKind kind) =>
        kind switch
        {
            EgressKind.Connect => "connect",
            EgressKind.Dns => "dns",
            _ => "pending",
        };

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }
}
