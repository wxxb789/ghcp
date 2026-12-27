namespace Ghcp.Harness

open System.Text.Json

/// The analyzer child's memory budget: one measurement, one budget, shared by the gate check, the
/// self-test proof case and the `gate` JSON report. Nothing here parses a log or a process listing.
module AnalyzerHostMemory =

    /// Budget for both peaks of any analyzer child over one gate run. On main the unbounded cache
    /// peaked at 11,364 MiB working set / 9,573 MiB private bytes; PR #35 measured 5,357 MiB / 4,771
    /// MiB. Streaming one cell through the batched C# guards now peaks at 2,458 MiB / 2,388 MiB, and
    /// the separate F# scrape server peaks at 3,087 MiB / 2,638 MiB. 4 GiB is the highest measured
    /// peak plus ~30% headroom for a newer Roslyn, an added project and the fixture corpus.
    [<Literal>]
    let BudgetBytes = 4_294_967_296L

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
          // A missing process reading fails too: the guard proves a measurement, not just a small one.
          Ok =
            peakWorkingSet > 0L
            && peakPrivate > 0L
            && peakWorkingSet <= BudgetBytes
            && peakPrivate <= BudgetBytes }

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
              match server.Requests with
              | _ :: _ ->
                  let busiest = server.Requests |> List.maxBy (fun item -> item.PeakWorkingSetBytes)
                  sprintf
                      "%s (%s): %s working set, %s private bytes (%d requests, largest %s, %d ms)"
                      server.Root
                      server.Kind
                      (mib server.PeakWorkingSetBytes)
                      (mib server.PeakPrivateBytes)
                      server.Requests.Length
                      busiest.Label
                      busiest.WallMs
              | [] ->
                  sprintf
                      "%s (%s): %s working set, %s private bytes (no requests)"
                      server.Root
                      server.Kind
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
            writer.WriteString("kind", server.Kind)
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

    let private server peakWorkingSet peakPrivate : AnalyzerServerMemory =
        { Root = "self-test"
          Kind = "self-test"
          Requests = []
          PeakWorkingSetBytes = peakWorkingSet
          PeakPrivateBytes = peakPrivate }

    /// The budget verdict is the regression gate: a reading under budget passes, a peak over budget
    /// on either counter fails, and a missing reading fails instead of looking small.
    let selfTest () : bool * string =
        let within = verdict [ server 1024L 1024L ]
        let overWorkingSet = verdict [ server (BudgetBytes + 1L) 1024L ]
        let overPrivate = verdict [ server 1024L (BudgetBytes + 1L) ]
        let previousPeak = verdict [ server 5_618_081_792L 5_003_296_768L ]
        let missing = verdict [ server 0L 0L ]
        let noServer = verdict []
        let passed =
            within.Ok
            && not overWorkingSet.Ok
            && not overPrivate.Ok
            && not previousPeak.Ok
            && not missing.Ok
            && not noServer.Ok
        passed,
        sprintf
            "under budget %b, over working set %b, over private %b, previous peak rejected %b, missing reading %b, no server %b"
            within.Ok
            overWorkingSet.Ok
            overPrivate.Ok
            (not previousPeak.Ok)
            missing.Ok
            noServer.Ok
