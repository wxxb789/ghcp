namespace Ghcp.Harness

open System.Text.Json

/// The analyzer child's memory budget: one measurement, one budget, shared by the gate check, the
/// self-test proof case and the `gate` JSON report. Nothing here parses a log or a process listing.
module AnalyzerHostMemory =

    /// Budget for both peaks of the long-lived analyzer child over one gate `guards` run. The
    /// unbounded compilation cache this guard replaced reached 8.9 GiB private bytes; the fixed host
    /// keeps one compilation per project path, so the peak follows the widest build matrix of a
    /// single scan. The number is the measured post-fix gate peak plus headroom for a newer Roslyn,
    /// an added project and the fixture corpus growing.
    [<Literal>]
    let BudgetBytes = 8_000_000_000L

    /// The standalone proof case runs the guard whose build matrix compiles the whole solution in
    /// Debug, Release and every tier-1 RID cell. In the gate it reuses the warm server, so the extra
    /// measurement is a cache hit for the inputs the guard already compiled.
    let standardGuard = "trust-guard"

    let private mib (bytes: int64) : string =
        sprintf "%d MiB" (bytes / 1048576L)

    let verdict (servers: AnalyzerServerMemory list) : AnalyzerMemoryVerdict =
        let peakWorkingSet = servers |> List.fold (fun peak item -> max peak item.PeakWorkingSetBytes) 0L
        let peakPrivate = servers |> List.fold (fun peak item -> max peak item.PeakPrivateBytes) 0L

        { PeakWorkingSetBytes = peakWorkingSet
          PeakPrivateBytes = peakPrivate
          BudgetBytes = BudgetBytes
          Servers = servers.Length
          Requests = servers |> List.sumBy (fun item -> item.Requests.Length)
          Ok = peakWorkingSet <= BudgetBytes && peakPrivate <= BudgetBytes }

    let describe (value: AnalyzerMemoryVerdict) : string =
        sprintf
            "peak working set %s, peak private bytes %s, budget %s, %d server(s), %d request(s)"
            (mib value.PeakWorkingSetBytes)
            (mib value.PeakPrivateBytes)
            (mib value.BudgetBytes)
            value.Servers
            value.Requests

    let describeServers (servers: AnalyzerServerMemory list) : string list =
        [ for server in servers do
              let busiest =
                  server.Requests |> List.sortByDescending (fun item -> item.PeakWorkingSetBytes) |> List.tryHead
              match busiest with
              | Some request ->
                  sprintf
                      "%s: %s working set, %s private bytes (%d requests, largest %s, %d ms)"
                      server.Root
                      (mib server.PeakWorkingSetBytes)
                      (mib server.PeakPrivateBytes)
                      server.Requests.Length
                      request.Label
                      request.WallMs
              | None ->
                  sprintf
                      "%s: %s working set, %s private bytes (no requests)"
                      server.Root
                      (mib server.PeakWorkingSetBytes)
                      (mib server.PeakPrivateBytes) ]

    let writeJson (writer: Utf8JsonWriter) (servers: AnalyzerServerMemory list) : unit =
        let value = verdict servers
        writer.WriteStartObject("analyzerMemory")
        writer.WriteNumber("budgetBytes", value.BudgetBytes)
        writer.WriteNumber("peakWorkingSetBytes", value.PeakWorkingSetBytes)
        writer.WriteNumber("peakPrivateBytes", value.PeakPrivateBytes)
        writer.WriteBoolean("ok", value.Ok)
        writer.WriteNumber("servers", value.Servers)
        writer.WriteStartArray("processes")

        for server in servers do
            writer.WriteStartObject()
            writer.WriteString("root", server.Root)
            writer.WriteNumber("peakWorkingSetBytes", server.PeakWorkingSetBytes)
            writer.WriteNumber("peakPrivateBytes", server.PeakPrivateBytes)
            writer.WriteStartArray("requests")

            for request in server.Requests do
                writer.WriteStartObject()
                writer.WriteString("label", request.Label)
                writer.WriteNumber("wallMs", request.WallMs)
                writer.WriteNumber("peakWorkingSetBytes", request.PeakWorkingSetBytes)
                writer.WriteNumber("peakPrivateBytes", request.PeakPrivateBytes)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()

    /// Runs the standard scan and returns the budget verdict. This is the self-test proof case and
    /// the standalone measurement; the gate check reads the same report after its own guards ran.
    let proof (root: string) : bool * string =
        let findings = AnalyzerHost.scan root standardGuard
        let hostFailures =
            findings |> List.filter (fun item -> item.Rule = "SCAN.host" || item.Rule = "SCAN.compilation-error")
        let value = verdict (AnalyzerHost.memoryReport())
        let detail = describe value

        match hostFailures with
        | [] -> value.Ok, detail
        | failure :: _ -> false, sprintf "%s; the scan itself failed: %s %s" detail failure.Rule failure.Message
