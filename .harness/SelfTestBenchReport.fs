namespace Ghcp.Harness

/// Report regressions from the round-1 review: floor-limited headline cells, ghcp's own measured overhead,
/// reproduction commands rebuilt from a row's own settings, fail-closed target completeness and the host
/// condition statement. Fixtures come from `SelfTestBench`, so the checks run against the same rows the
/// deterministic-render tests use.
module SelfTestBenchReport =

    open System

    let private render (documents: (string * string) list) =
        BenchReportRender.renderDocuments (Some "abc123") documents None [] SelfTestBench.reportParity

    let private renderRerun (documents: (string * string) list) (rerun: (string * string) list) =
        BenchReportRender.renderDocuments (Some "abc123") documents (Some "bbb") rerun SelfTestBench.reportParity

    let private v3SteadyRow =
        """{"schema_version":3,"kind":"macro","source":{"commit":"abc123","dirty":false},"scenario":"S1","concurrency":32,"duration_seconds":30,"warmup_seconds":10,"repetitions":5,"inter_event_ms":0,"stamp_events":true,"label":"M5 steady","runtime_identifier":"win-x64","settings":{"targets":["direct","ghcp","node","bun"],"upstream_queue_concurrency":32,"runtime_stats":true,"trace_gc":true},"steady":{"seconds":60,"requests":300,"errors":0},"targets":{"direct":{"measured_requests":3},"ghcp":{"measured_requests":3},"node":{"measured_requests":3},"bun":{"measured_requests":3}},"comparisons":{}}"""

    let private v2RootFlagsRow =
        """{"schema_version":2,"kind":"macro","source":{"commit":"abc123","dirty":false},"scenario":"S1","concurrency":1,"duration_seconds":30,"warmup_seconds":10,"repetitions":5,"runtime_stats":true,"trace_gc":true,"settings":{"targets":["direct","ghcp"],"upstream_queue_concurrency":32},"targets":{"direct":{"measured_requests":3},"ghcp":{"measured_requests":3}},"comparisons":{}}"""

    let private coldPhasesRow =
        """{"schema_version":2,"kind":"cold-start","source":{"commit":"abc123","dirty":false},"runs":5,"runtime_identifier":"win-x64","settings":{"timeout_seconds":30,"phases":true},"targets":{"ghcp":{"runs":5}}}"""

    /// One sweep cell that carries only the two-path target set: the report must reject it instead of rendering
    /// a reduced M3 measurement.
    let private twoTargetSweepRow =
        """{"schema_version":3,"kind":"macro","source":{"commit":"abc123","dirty":false},"scenario":"S1","concurrency":2,"duration_seconds":30,"warmup_seconds":10,"repetitions":5,"inter_event_ms":0,"stamp_events":false,"runtime_identifier":"win-x64","settings":{"targets":["direct","ghcp"],"upstream_queue_concurrency":512,"runtime_stats":true,"trace_gc":false},"targets":{"direct":{"measured_requests":3},"ghcp":{"measured_requests":3}},"comparisons":{}}"""

    let extraCases (root: string) : (string * Lazy<bool * string>) list =
        [ "bench.command-reconstructs-v3", lazy (
              let command = BenchReportCommands.commandFor (BenchReport.parseRow "steady.json" v3SteadyRow)

              let checks =
                  [ BenchJson.containsOrdinal command "--target direct,ghcp,node,bun"
                    BenchJson.containsOrdinal command "--steady-seconds 60"
                    BenchJson.containsOrdinal command "--runtime-stats"
                    BenchJson.containsOrdinal command "--trace-gc"
                    BenchJson.containsOrdinal command "--queue-concurrency 32"
                    BenchJson.containsOrdinal command "--label \"M5 steady\"" ]

              (checks |> List.forall id), command)
          "bench.command-v2-root-flags", lazy (
              let command = BenchReportCommands.commandFor (BenchReport.parseRow "v2.json" v2RootFlagsRow)

              let checks =
                  [ BenchJson.containsOrdinal command "--runtime-stats"
                    BenchJson.containsOrdinal command "--trace-gc"
                    not (BenchJson.containsOrdinal command "--steady-seconds")
                    not (BenchJson.containsOrdinal command "--label") ]

              (checks |> List.forall id), command)
          "bench.command-cold-start-phases", lazy (
              let command = BenchReportCommands.commandFor (BenchReport.parseRow "cold.json" coldPhasesRow)
              (BenchJson.containsOrdinal command "--phases" && BenchJson.containsOrdinal command "--timeout 30"), command)
          "bench.report-floor-limited-headline", lazy (
              match render (SelfTestBench.reportDocuments "abc123") with
              | Error message -> false, message
              | Ok text ->
                  let checks =
                      [ BenchJson.containsOrdinal text "Floor-limited rows print"
                        BenchJson.containsOrdinal text ">= 0.02x (floor-limited)"
                        BenchJson.containsOrdinal text "queue-bound: resolution floor exceeds the overhead (lower bound)"
                        BenchJson.containsOrdinal text "45236.00 us" ]

                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-ghcp-overhead", lazy (
              match render (SelfTestBench.reportDocuments "abc123") with
              | Error message -> false, message
              | Ok text ->
                  let checks =
                      [ BenchJson.containsOrdinal text "S1 c=1 ghcp added overhead p50 (the T2 quantity, target <= 250 us): 452.00 [451.00, 460.00]"
                        BenchJson.containsOrdinal text "| ghcp | ok | 452.00 [451.00, 460.00]"
                        BenchJson.containsOrdinal text "n/a (ghcp baseline)" ]

                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-rerun-floor-limited", lazy (
              match renderRerun (SelfTestBench.reportDocuments "abc123") (SelfTestBench.primaryDocuments "bbb") with
              | Error message -> false, message
              | Ok text ->
                  let checks =
                      [ BenchJson.containsOrdinal text "Cells inside the main interval: 42 of 42."
                        BenchJson.containsOrdinal text "Floor-limited main cells (lower-bound ratio, neither inside nor outside): 14."
                        BenchJson.containsOrdinal text "floor-limited (main ratio is a lower bound)" ]

                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.required-targets-fail-closed", lazy (
              let documents =
                  SelfTestBench.reportDocuments "abc123"
                  |> List.map (fun (name, json) ->
                      if name = "S1-c2-sweep.json" then
                          name, twoTargetSweepRow
                      else
                          name, json)

              match render documents with
              | Error message ->
                  (BenchJson.containsOrdinal message "S1 c=2 sweep macro lacks node and bun targets"), message
              | Ok _ -> false, "accepted a sweep row without node and bun")
          "bench.report-host-condition", lazy (
              match render (SelfTestBench.reportDocuments "abc123") with
              | Error message -> false, message
              | Ok text ->
                  let checks =
                      [ BenchJson.containsOrdinal text "## Host condition"
                        BenchJson.containsOrdinal text "records no host-load probe"
                        BenchJson.containsOrdinal text "non-monotonic" ]

                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-measured-primary-only", lazy (
              match render (SelfTestBench.reportDocuments "abc123") with
              | Error message -> false, message
              | Ok text ->
                  let checks =
                      [ BenchJson.containsOrdinal text "S1 c=1 node ratio p50"
                        not (BenchJson.containsOrdinal text "S1 c=2 node ratio p50")
                        not (BenchJson.containsOrdinal text "S1 c=256 node ratio p50") ]

                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-default-commit", lazy (
              let head = Repo.headSha root
              (BenchReportRender.resolveCommit root None = Some head
               && BenchReportRender.resolveCommit root (Some "abc") = Some "abc"),
              sprintf "head=%s" head) ]
