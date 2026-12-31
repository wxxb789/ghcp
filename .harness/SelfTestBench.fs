namespace Ghcp.Harness

module SelfTestBench =

    open System
    open System.Globalization
    open System.IO
    open System.Text.Json

    let private s1 = "Ghcp.Benchmarks.JsonStreamRewriterBenchmarks.S1RequestThroughFullPlan"
    let private s2 = "Ghcp.Benchmarks.JsonStreamRewriterBenchmarks.S2ChunkProjection"
    let private sse = "Ghcp.Benchmarks.SseFrameReaderBenchmarks.ParseWholePayload"

    let private skipS1 = "SKIP micro.s1-request-allocation (filtered out)"
    let private skipS2 = "SKIP micro.s2-chunk-allocation (filtered out)"
    let private missingS1 = "FAIL micro.s1-request-allocation (no allocation row for " + s1 + ")"
    let private failedS1 = "FAIL micro.s1-request-allocation (benchmark failed)"
    let private passS2 = "PASS micro.s2-chunk-allocation (0 B <= 256 B)"
    let private dryS2 = "  micro.s2-chunk-allocation: 0 B (dry job: thresholds are enforced with --job short)"
    let private pass = "BENCH-MICRO: PASS"
    let private fail = "BENCH-MICRO: FAIL"

    let private allocated bytes = BenchMicro.Allocated bytes

    let private verdictCase name job filter selected readings exitCode lines =
        "bench.micro-" + name,
        lazy
            let outcome = BenchMicro.judge job filter (Set.ofList selected) (Map.ofList readings)
            (outcome.ExitCode = exitCode && outcome.Lines = lines), String.concat " | " outcome.Lines

    // ---- Report fixtures: one clean commit with every required cell, small enough to render instantly ----

    let private reportTarget (steady: bool) (samples: string) : string =
        sprintf
            """{"repetitions":[[%s],[%s]],"ttfb_repetitions":[[%s],[%s]],"event_repetitions":[[%s],[%s]],"measured_requests":3,"errors":0,"requests_per_second":100.0,"cpu":{"cpu_ms":0.0,"requests_per_cpu_second":10.0},"rss":{"idle_bytes":1,"steady_bytes":%s,"final_bytes":2},"gc":{"status":"n/a","reason":"pipe-buffered"}}"""
            samples
            samples
            samples
            samples
            samples
            samples
            (if steady then "3000.0" else "null")

    let private reportComparison (floorLimited: bool) : string =
        sprintf
            """{"p50":{"estimate":742.3,"lower":1.0,"upper":2.0},"ratio_p50":{"estimate":1.52,"lower":1.51,"upper":1.53},"floor_limited_p50":%s,"floor_limited_ratio_p50":0.02,"target_met":false,"samples_insufficient":true,"samples_reason":"insufficient samples (2 requests < 20)"}"""
            (if floorLimited then "true" else "false")

    /// ghcp's own comparison: measured deltas against direct, no runtime ratio (it is the baseline). The TTFB
    /// p50 upper bound sits above the 45236 us floor, so a fixture TTFB ratio is not floor-limited.
    let private reportBaselineComparison : string =
        """{"p50":{"estimate":452.0,"lower":451.0,"upper":460.0},"p99":{"estimate":900.0,"lower":880.0,"upper":950.0},"ttfb_p50":{"estimate":50000.0,"lower":49000.0,"upper":52000.0},"event_p99":{"estimate":700.0,"lower":650.0,"upper":750.0}}"""

    let private reportMacro (commit: string) (scenario: string) (concurrency: int) (dirty: bool) (variant: string) : string =
        let queue = if variant = "sweep" then 512 else 32
        let interEvent = if variant = "m2c" then 5 else 0
        let steady = if variant = "steady" then ",\"steady\":{\"seconds\":60,\"requests\":300,\"errors\":0}" else ""

        sprintf
            """{"schema_version":2,"kind":"macro","source":{"commit":"%s","dirty":%s},"scenario":"%s","concurrency":%d,"duration_seconds":1,"warmup_seconds":0,"repetitions":2,"inter_event_ms":%d,"stamp_events":true,"runtime_stats":true,"trace_gc":true,"runtime_identifier":"win-x64","machine":"quiet-host","os":"Linux","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","mode":"stream","floor_us":45236.0,"runtimes":{"node":"v26.15.1","bun":"1.5.0"},"settings":{"targets":["direct","ghcp","node","bun"],"upstream_queue_concurrency":%d},"targets":{"direct":%s,"ghcp":%s,"node":%s,"bun":%s},"comparisons":{"ghcp":%s,"node":%s,"bun":%s}%s}"""
            commit
            (if dirty then "true" else "false")
            scenario
            concurrency
            interEvent
            queue
            (reportTarget (variant = "steady") "1.0,1.1,1.2")
            (reportTarget (variant = "steady") "2.0,2.1,2.2")
            (reportTarget (variant = "steady") "3.0,3.1,3.2")
            (reportTarget (variant = "steady") "4.0,4.1,4.2")
            reportBaselineComparison
            (reportComparison true)
            (reportComparison false)
            steady

    let private reportCold (commit: string) : string =
        sprintf
            """{"schema_version":2,"kind":"cold-start","source":{"commit":"%s","dirty":false},"scenario":"S1","runs":2,"runtime_identifier":"win-x64","machine":"quiet-host","os":"Linux","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","runtimes":{"node":"v26.15.1","bun":"1.5.0"},"settings":{"timeout_seconds":30},"targets":{"ghcp":{"runs":2,"errors":0,"samples_ms":[10.0,12.0],"p50_ms":11.0,"p95_ms":12.0,"min_ms":10.0,"max_ms":12.0},"node":{"status":"n/a","reason":"x"}}}"""
            commit

    let private reportSize (commit: string) : string =
        sprintf
            """{"schema_version":2,"kind":"size","source":{"commit":"%s","dirty":false},"runtime_identifier":"win-x64","machine":"quiet-host","os":"Linux","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","runtimes":{"node":"v26.15.1","bun":"1.5.0"},"ghcp":{"single_file_bytes":1000},"ghc_proxy":{"package_bytes":2000,"node_executable_bytes":500,"with_node_bytes":2500,"bun_executable_bytes":null,"bun_status":"n/a"},"ratios":{"package_over_ghcp":2.0}}"""
            commit

    /// One macro row per required cell: the primary S1-S7 x c=1,32 pass, the M2(c) inter-event cells, the M3
    /// sweep, the M5 steady window, plus cold start and size, all on one clean commit.
    let reportDocuments (commit: string) : (string * string) list =
        [ for scenario in BenchReport.Scenarios do
              for concurrency in BenchReport.Concurrencies do
                  yield sprintf "%s-c%d.json" scenario concurrency, reportMacro commit scenario concurrency false "primary" ]
        @ [ for scenario in BenchReport.InterEventScenarios do
                yield sprintf "%s-c1-m2c.json" scenario, reportMacro commit scenario 1 false "m2c" ]
        @ [ for concurrency in BenchReport.SweepConcurrencies do
                yield sprintf "S1-c%d-sweep.json" concurrency, reportMacro commit "S1" concurrency false "sweep" ]
        @ [ "S1-c32-steady.json", reportMacro commit "S1" 32 false "steady"
            "cold.json", reportCold commit
            "size.json", reportSize commit ]

    /// Only the 14 primary S1-S7 x c=1,32 rows: exactly what the operator re-run repeats.
    let primaryDocuments (commit: string) : (string * string) list =
        [ for scenario in BenchReport.Scenarios do
              for concurrency in BenchReport.Concurrencies do
                  yield sprintf "%s-c%d.json" scenario concurrency, reportMacro commit scenario concurrency false "primary" ]

    let reportParity : BenchParity.ParityTable =
        { Rows =
            [ { Line = 12
                Surface = "GET /"
                Priority = "P0"
                Goals = [ { Id = "0001"; Status = "Done" } ] } ]
          Findings = [] }

    let private parseReportCase =
        lazy
            let parsed =
                BenchMicro.parseReport
                    """{"Benchmarks":[{"FullName":"a","Memory":{"BytesAllocatedPerOperation":424.5}},{"FullName":"b","Memory":{"BytesAllocatedPerOperation":null}},{"FullName":"c","Memory":{"BytesAllocatedPerOperation":5000000000}},{"FullName":"d","Memory":{"BytesAllocatedPerOperation":4096}},{"FullName":"e","Statistics":null,"Memory":{"BytesAllocatedPerOperation":0}}]}"""

            let expected =
                Map.ofList
                    [ "a", allocated 425L
                      "b", BenchMicro.Failed
                      "c", allocated 5000000000L
                      "d", allocated 4096L
                      "e", BenchMicro.Failed ]

            let malformed =
                match BenchMicro.parseReport "{not json" with
                | Error _ -> true
                | Ok _ -> false

            let rejects report message = BenchMicro.parseReport report = Error message

            let negativeInteger =
                rejects
                    """{"Benchmarks":[{"FullName":"a","Memory":{"BytesAllocatedPerOperation":-1}}]}"""
                    "BytesAllocatedPerOperation is negative"

            let negativeFraction =
                rejects
                    """{"Benchmarks":[{"FullName":"a","Memory":{"BytesAllocatedPerOperation":-0.5}}]}"""
                    "BytesAllocatedPerOperation is negative"

            let overflow =
                rejects
                    """{"Benchmarks":[{"FullName":"a","Memory":{"BytesAllocatedPerOperation":9223372036854775808}}]}"""
                    "BytesAllocatedPerOperation exceeds Int64.MaxValue"

            (parsed = Ok expected && malformed && negativeInteger && negativeFraction && overflow),
            sprintf
                "fractional/null/large parsed=%b, malformed rejected=%b, negative rejected=%b/%b, overflow rejected=%b"
                (parsed = Ok expected)
                malformed
                negativeInteger
                negativeFraction
                overflow

    let cases : (string * Lazy<bool * string>) list =
        [ verdictCase
              "filter-empty"
              (Some "short")
              (Some "*NoSuchBenchmark*")
              []
              []
              1
              [ skipS1; skipS2; "FAIL micro.filter-empty (no benchmark matched filter '*NoSuchBenchmark*')"; fail ]
          verdictCase
              "filter-subset"
              (Some "short")
              (Some "*S1*")
              [ s1 ]
              [ (s1, allocated 100L) ]
              0
              [ "PASS micro.s1-request-allocation (100 B <= 4096 B)"; skipS2; pass ]
          verdictCase
              "over-limit"
              None
              None
              [ s1; s2 ]
              [ s1, allocated 4097L; s2, allocated 0L ]
              1
              [ "FAIL micro.s1-request-allocation (4097 B > 4096 B)"; passS2; fail ]
          verdictCase "missing-row" None None [ s1; s2 ] [ (s2, allocated 0L) ] 1 [ missingS1; passS2; fail ]
          verdictCase "dry-missing-row" (Some "dry") None [ s1; s2 ] [ (s2, allocated 0L) ] 1 [ missingS1; dryS2; fail ]
          verdictCase
              "dry-failure-propagates"
              (Some "dry")
              None
              [ s1; s2 ]
              [ s1, BenchMicro.Failed; s2, allocated 0L ]
              1
              [ failedS1; dryS2; fail ]
          verdictCase
              "short-failure-propagates"
              (Some "short")
              None
              [ s1; s2 ]
              [ s1, BenchMicro.Failed; s2, allocated 0L ]
              1
              [ failedS1; passS2; fail ]
          verdictCase
              "filter-no-threshold"
              (Some "dry")
              (Some "*SseFrameReaderBenchmarks*")
              [ sse ]
              [ (sse, allocated 4080L) ]
              0
              [ skipS1; skipS2; pass ]
          verdictCase
              "filter-failed-non-threshold"
              (Some "short")
              (Some "*SseFrameReaderBenchmarks*")
              [ sse ]
              [ (sse, BenchMicro.Failed) ]
              1
              [ skipS1; skipS2; "FAIL " + sse + " (benchmark failed)"; fail ]
          verdictCase
              "dry-missing-non-threshold"
              (Some "dry")
              (Some "*SseFrameReaderBenchmarks*")
              [ sse ]
              []
              1
              [ skipS1; skipS2; "FAIL " + sse + " (no benchmark row)"; fail ]
          "bench.micro-parse-report", parseReportCase ]

    let extraCases (root: string) : (string * Lazy<bool * string>) list =
        [ "bench.baseline-pin", lazy (
              let entry = BenchBaseline.entryScript root
              let packageOk =
                  try
                      use document = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(root, "bench", "baseline", "package.json")))
                      let dependency =
                          BenchJson.tryProperty "dependencies" document.RootElement
                          |> Option.bind (fun dependencies -> BenchJson.tryProperty "ghc-proxy" dependencies)
                          |> BenchJson.stringValue
                      dependency = Some BenchBaseline.PinnedVersion
                  with _ -> false
              let lockOk =
                  try
                      use document = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(root, "bench", "baseline", "package-lock.json")))
                      let rootElement = document.RootElement
                      let declared =
                          BenchJson.tryProperty "packages" rootElement
                          |> Option.bind (fun packages -> BenchJson.tryProperty "" packages)
                          |> Option.bind (fun rootPackage -> BenchJson.tryProperty "dependencies" rootPackage)
                          |> Option.bind (fun dependencies -> BenchJson.tryProperty "ghc-proxy" dependencies)
                          |> BenchJson.stringValue
                      let install =
                          BenchJson.tryProperty "packages" rootElement
                          |> Option.bind (fun packages -> BenchJson.tryProperty "node_modules/ghc-proxy" packages)
                      let version = install |> Option.bind (fun value -> BenchJson.tryProperty "version" value) |> BenchJson.stringValue
                      let resolved = install |> Option.bind (fun value -> BenchJson.tryProperty "resolved" value) |> BenchJson.stringValue
                      declared = Some BenchBaseline.PinnedVersion
                      && version = Some BenchBaseline.PinnedVersion
                      && (resolved |> Option.exists (fun url -> BenchJson.containsOrdinal url "registry.npmjs.org"))
                  with _ -> false
              (BenchBaseline.PinnedVersion = "0.12.6"
               && packageOk
               && lockOk
               && BenchJson.containsOrdinal entry "ghc-proxy"
               && BenchJson.containsOrdinal entry "main.mjs"),
              sprintf "pin=%s package=%b lock=%b entryMatches=%b" BenchBaseline.PinnedVersion packageOk lockOk (BenchJson.containsOrdinal entry "main.mjs"))
          "bench.stamp-marker", lazy (
              let stripped = BenchJson.stripStampMarker "prefix[[ghcp-send=00000000000000000042]]suffix"
              let partial = BenchJson.stripStampMarker "prefix[[ghcp-send=42]]suffix"
              (stripped = "prefixsuffix" && partial = "prefix[[ghcp-send=42]]suffix"),
              sprintf "stripped=%s partial=%s" stripped partial)
          "bench.floor-limited", lazy (
              let floor = 45236.0
              let ghcp : BenchStatistics.Interval = { Estimate = 452.0; Lower = 451.0; Upper = 491.7 }
              let other : BenchStatistics.Interval = { Estimate = 742.3; Lower = 740.0; Upper = 744.0 }
              let limited = BenchStatistics.floorLimited ghcp.Upper floor
              let ratio = BenchStatistics.floorLimitedRatio other.Estimate floor
              (limited
               && not (BenchStatistics.floorLimited 50000.0 floor)
               && System.Math.Abs(ratio - 742.3 / floor) < 1e-9
               && not (BenchStatistics.meetsTarget ratio)
               && BenchStatistics.meetsTarget 100.0),
              sprintf "limited=%b ratio=%.6f" limited ratio)
          "bench.report-floor-limited", lazy (
              match BenchReportRender.renderDocuments (Some "abc123") (reportDocuments "abc123") None [] reportParity with
              | Error message -> false, message
              | Ok rendered ->
                  let checks =
                      [ BenchJson.containsOrdinal rendered ">= 0.02x (floor-limited)"
                        BenchJson.containsOrdinal rendered "target not met"
                        BenchJson.containsOrdinal rendered "n/a (insufficient samples (2 requests < 20))"
                        BenchJson.containsOrdinal rendered "floor 45236.00 us"
                        BenchJson.containsOrdinal rendered "n/a (deterministic snapshot)" ]
                  checks |> List.forall id, sprintf "checks=%A" checks)
          "bench.known-deltas", lazy (
              match BenchEquivalence.loadEntries root, BenchEquivalence.loadParityRows root with
              | Ok entries, Ok parity ->
                  let clean = BenchEquivalence.validate entries parity
                  let missing = entries |> List.filter (fun entry -> entry.Id <> "chat-token-field")
                  let missingErrors = BenchEquivalence.validate missing parity
                  let wrongKind =
                      entries
                      |> List.map (fun entry ->
                          if entry.Id = "runtime-error-message" then { entry with Kind = BenchEquivalence.Exclude } else entry)
                  let kindErrors = BenchEquivalence.validate wrongKind parity
                  let duplicate =
                      entries @ [ (List.head entries) ]
                  let duplicateErrors = BenchEquivalence.validate duplicate parity
                  (clean.IsEmpty
                   && not missingErrors.IsEmpty
                   && not kindErrors.IsEmpty
                   && not duplicateErrors.IsEmpty
                   && entries.Length = 42),
                  sprintf
                      "entries=%d clean=%d missing=%d wrong-kind=%d duplicate=%d"
                      entries.Length
                      clean.Length
                      missingErrors.Length
                      kindErrors.Length
                      duplicateErrors.Length
              | Error message, _
              | _, Error message -> false, message)
          "bench.gc-trace", lazy (
              let text =
                  "[1234] 52 ms: Scavenge 5.5 (7.6) -> 5.0 (7.9) MB, pooled: 0.0 MB, 1.13 / 0.00 ms, unavailable\n"
                  + "[1234] 77 ms: Mark-Compact 10.1 (12.3) -> 8.4 (10.0) MB, pooled: 0.2 MB, 4.25 / 0.00 ms\n"
                  + "noise line\n"
                  + "[1234] 90 ms: Minor Mark-Sweep 9.0 (10.0) -> 8.0 (9.0) MB, pooled: 0.0 MB, 0.50 / 0.00 ms\n"
              let count, pause = BenchProcesses.parseTraceGcText text
              (count = 3 && Math.Abs(pause - 5.88) < 0.0001), sprintf "count=%d pause=%.2f" count pause)
          "bench.isolation-path", lazy (
              let directory = Path.Combine(Path.GetTempPath(), "ghcp-isolation-" + Guid.NewGuid().ToString("N"))
              let good = Path.Combine(directory, "good")
              let bad = Path.Combine(directory, "bad")
              Directory.CreateDirectory good |> ignore
              Directory.CreateDirectory bad |> ignore
              try
                  File.WriteAllText(Path.Combine(bad, "code"), "")
                  let raw = good + string Path.PathSeparator + bad + string Path.PathSeparator + good
                  let cleaned, removed = BenchProcesses.sanitizePath raw
                  let containsBad = BenchJson.containsOrdinal cleaned bad
                  let containsGood = BenchJson.containsOrdinal cleaned good
                  (removed = 1 && not containsBad && containsGood), sprintf "removed=%d good=%b bad=%b" removed containsGood containsBad
              finally
                  if Directory.Exists directory then Directory.Delete(directory, recursive = true))
          "bench.report-v2-deterministic", lazy (
              let documents = reportDocuments "abc123"

              let parity =
                  { reportParity with
                      Rows =
                        reportParity.Rows
                        @ [ { Line = 30
                              Surface = "POST /v1/messages"
                              Priority = "P1 (D4)"
                              Goals = [ { Id = "0007a"; Status = "Done" } ] } ] }

              match BenchReportRender.renderDocuments (Some "abc123") documents None [] parity with
              | Error message -> false, message
              | Ok rendered ->
                  let again = BenchReportRender.renderDocuments (Some "abc123") documents None [] parity

                  let checks =
                      [ again = Ok rendered
                        BenchJson.containsOrdinal rendered "## Measured vs predicted"
                        BenchJson.containsOrdinal rendered "M1 overhead"
                        BenchJson.containsOrdinal rendered "M7 binary"
                        BenchJson.containsOrdinal rendered "## Headline ratios (M1/M2)"
                        BenchJson.containsOrdinal rendered "## Parity completeness (P0/P1)"
                        BenchJson.containsOrdinal rendered "2 P0/P1 rows"
                        BenchJson.containsOrdinal rendered "macOS is not covered"
                        not (BenchJson.containsOrdinal rendered (Path.GetTempPath())) ]
                  (checks |> List.forall id),
                  sprintf "%d chars deterministic=%b checks=%A" rendered.Length checks.Head checks)
          "bench.ratio-interval", lazy (
              let direct = [| [| 1.0; 2.0; 3.0 |] |]
              let ghcp = [| [| 3.0; 4.0; 5.0 |] |]
              let node = [| [| 11.0; 12.0; 13.0 |] |]
              let interval = (BenchStatistics.ratioIntervals [| 0.5 |] 200 20260102 direct ghcp node)[0]
              (Math.Abs(interval.Estimate - 5.0) < 0.001
               && interval.Lower > 0.0
               && interval.Upper >= interval.Lower
               && interval.Lower <= interval.Estimate + 0.001
               && interval.Estimate <= interval.Upper + 0.001),
              sprintf "estimate=%.3f lower=%.3f upper=%.3f" interval.Estimate interval.Lower interval.Upper)
          "bench.profile-fit", lazy (
              let exact = BenchProfile.fitFixedAndPerByte [ 0, 10.0; 1000, 110.0; 10_000, 1010.0 ]
              let exactOk =
                  match exact with
                  | Some fit ->
                      Math.Abs(fit.FixedUs - 10.0) < 1e-6
                      && Math.Abs(fit.UsPerKb - 102.4) < 1e-6
                      && Math.Abs(fit.R2 - 1.0) < 1e-9
                      && fit.Points = 3
                  | None -> false
              let tooFew = (BenchProfile.fitFixedAndPerByte [ 1, 1.0; 2, 2.0 ]).IsNone
              let sameSize =
                  (BenchProfile.fitFixedAndPerByte [ 204_801, 1.0; 204_801, 2.0; 204_804, 3.0 ]).IsNone
              let noisy =
                  match BenchProfile.fitFixedAndPerByte [ 0, 0.0; 1000, 1000.0; 10_000, 0.0 ] with
                  | Some fit -> fit.R2 >= 0.0 && fit.R2 < 0.9
                  | None -> false
              (exactOk && tooFew && sameSize && noisy),
              sprintf "exact=%A tooFew=%b sameSize=%b noisy=%b" exact tooFew sameSize noisy)
          "bench.profile-validate", lazy (
              let baseline: BenchProfile.ProfileOptions =
                  { Scenarios = [ "S1" ]
                    Targets = [ "ghcp"; "direct" ]
                    Concurrency = [ 1 ]
                    DurationSeconds = 1.0
                    WarmupSeconds = 0.0
                    Repetitions = 1
                    InterEventMs = 0
                    StampEvents = false
                    ProxyCores = 2
                    QueueConcurrency = None
                    SkipPublish = true
                    Label = None
                    Json = None }
              let targetMessage =
                  match BenchProfile.validateOptions { baseline with Targets = [ "bogus" ] } with
                  | Error message -> message
                  | Ok() -> ""
              let queueMessage =
                  match BenchProfile.validateOptions { baseline with Concurrency = [ 1; 32 ]; QueueConcurrency = Some 8 } with
                  | Error message -> message
                  | Ok() -> ""
              (targetMessage = "unknown bench target: bogus"
               && queueMessage = "bench profile --queue-concurrency must be >= max concurrency (32)"
               && BenchProfile.validateOptions baseline = Ok()),
              sprintf "target=%s queue=%s" targetMessage queueMessage)
          "bench.profile-cell-pass", lazy (
              let checks =
                  [ not (BenchProfile.cellPassed 0 0)
                    not (BenchProfile.cellPassed 5 1)
                    BenchProfile.cellPassed 5 0
                    BenchProfile.cellPassed 20 0 ]
              (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.cold-start-phases", lazy (
              let plain = BenchColdStart.acceptFields false (ResizeArray [ 2.0; 1.0; 3.0 ])
              let empty = BenchColdStart.acceptFields true (ResizeArray<float>())
              let fields = BenchColdStart.acceptFields true (ResizeArray [ 2.0; 1.0; 3.0 ])
              let values = fields |> List.map snd
              (plain.IsEmpty
               && empty.IsEmpty
               && fields |> List.map fst = [ "accept_p50_ms"; "accept_p95_ms"; "accept_min_ms" ]
               && values |> List.forall (fun value -> value > 0.0)),
              sprintf "plain=%A empty=%A fields=%A" plain empty fields)
          "bench.text-tokens", lazy (
              let checks =
                  [ BenchText.tokens "P1 (D4)" = [ "P1"; "D4" ]
                    BenchText.tokens "0007 Part A" = [ "0007"; "Part"; "A" ]
                    BenchText.tokens "P0/P1" = [ "P0/P1" ]
                    BenchText.beforeFirst '-' "0021a-cli-ops-diagnostics" = "0021a"
                    BenchText.isGoalIdShape "0024"
                    BenchText.isGoalIdShape "0007a"
                    not (BenchText.isGoalIdShape "P1")
                    not (BenchText.isGoalIdShape "2026-12-31")
                    BenchText.startsWithOrdinal "abc" "abcdef"
                    not (BenchText.startsWithOrdinal "abd" "abcdef")
                    not (BenchText.startsWithOrdinal "abcdefg" "abcdef") ]
              (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-rc-selects", lazy (
              match BenchReportRender.renderDocuments None (reportDocuments "abc123") None [] reportParity with
              | Error message -> false, message
              | Ok rendered ->
                  let checks =
                      [ BenchJson.containsOrdinal rendered "Selected rows: commit `abc123`"
                        BenchJson.containsOrdinal rendered "Files in the set: 32"
                        BenchJson.containsOrdinal rendered "Excluded legacy rows"
                        BenchJson.containsOrdinal rendered "S7 c=32"
                        BenchJson.containsOrdinal rendered "S2-c1-m2c.json"
                        BenchJson.containsOrdinal rendered "S1-c256-sweep.json"
                        BenchJson.containsOrdinal rendered "S1-c32-steady.json" ]
                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-rc-rejects", lazy (
              let documents = reportDocuments "abc123"

              let mixed =
                  documents @ [ ("extra.json", reportMacro "def456" "S1" 1 false "primary") ]

              let dirty =
                  ("S1-c1.json", reportMacro "abc123" "S1" 1 true "primary") :: (documents |> List.filter (fun (name, _) -> name <> "S1-c1.json"))

              let incomplete = documents |> List.filter (fun (name, _) -> name <> "S7-c32.json")

              let wrongCommit = BenchReportRender.renderDocuments (Some "deadbeef") documents None [] reportParity

              let code =
                  [ match BenchReportRender.renderDocuments None mixed None [] reportParity with
                    | Error message -> message
                    | Ok _ -> "accepted"
                    match BenchReportRender.renderDocuments None dirty None [] reportParity with
                    | Error message -> message
                    | Ok _ -> "accepted"
                    match BenchReportRender.renderDocuments None incomplete None [] reportParity with
                    | Error message -> message
                    | Ok _ -> "accepted"
                    match wrongCommit with
                    | Error message -> message
                    | Ok _ -> "accepted" ]

              let checks =
                  [ BenchJson.containsOrdinal code.[0] "mixes commits"
                    BenchJson.containsOrdinal code.[1] "dirty rows"
                    BenchJson.containsOrdinal code.[2] "S7 c=32 primary macro"
                    BenchJson.containsOrdinal code.[3] "selected no clean" ]
              (checks |> List.forall id), sprintf "checks=%A errors=%A" checks code)
          "bench.report-rc-variants", lazy (
              let documents = reportDocuments "abc123"

              let without (name: string) = documents |> List.filter (fun (file, _) -> file <> name)

              let code =
                  [ for name in [ "S2-c1-m2c.json"; "S1-c256-sweep.json"; "S1-c32-steady.json"; "cold.json"; "size.json" ] do
                        match BenchReportRender.renderDocuments None (without name) None [] reportParity with
                        | Error message -> yield message
                        | Ok _ -> yield "accepted" ]

              let checks =
                  [ BenchJson.containsOrdinal code.[0] "S2 c=1 m2c macro"
                    BenchJson.containsOrdinal code.[1] "S1 c=256 sweep macro"
                    BenchJson.containsOrdinal code.[2] "S1 c=32 steady macro"
                    BenchJson.containsOrdinal code.[3] "M6 cold-start"
                    BenchJson.containsOrdinal code.[4] "M7 size" ]
              (checks |> List.forall id), sprintf "checks=%A errors=%A" checks code)
          "bench.report-variant-classify", lazy (
              let classify (variant: string) (concurrency: int) =
                  BenchReport.variantOf (BenchReport.parseRow "x.json" (reportMacro "abc123" "S1" concurrency false variant))

              let checks =
                  [ classify "primary" 1 = "primary"
                    classify "primary" 32 = "primary"
                    classify "m2c" 1 = "m2c"
                    classify "sweep" 1 = "sweep"
                    classify "sweep" 32 = "sweep"
                    classify "steady" 32 = "steady" ]
              (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-m3-m5", lazy (
              match BenchReportRender.renderDocuments None (reportDocuments "abc123") None [] reportParity with
              | Error message -> false, message
              | Ok rendered ->
                  let checks =
                      [ BenchJson.containsOrdinal rendered "## Saturation sweep (M3)"
                        BenchJson.containsOrdinal rendered "max sustained ghcp"
                        BenchJson.containsOrdinal rendered "req/s/cpu-s"
                        BenchJson.containsOrdinal rendered "n/a (single aggregate window)"
                        BenchJson.containsOrdinal rendered "## Steady-state RSS (M5)"
                        BenchJson.containsOrdinal rendered "ghcp/runtime steady"
                        BenchJson.containsOrdinal rendered "n/a (single RSS snapshot)"
                        BenchJson.containsOrdinal rendered "n/a interval: single process CPU sample"
                        BenchJson.containsOrdinal rendered "variant" ]
                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-rerun-primary", lazy (
              match
                  BenchReportRender.renderDocuments (Some "abc123") (reportDocuments "abc123") (Some "bbb") (primaryDocuments "bbb") reportParity
              with
              | Error message -> false, message
              | Ok rendered ->
                  let checks =
                      [ BenchJson.containsOrdinal rendered "Re-run selection: commit `bbb`"
                        BenchJson.containsOrdinal rendered "Cells inside the main interval"
                        BenchJson.containsOrdinal rendered "verdict" ]
                  (checks |> List.forall id), sprintf "checks=%A" checks)
          "bench.report-rerun-missing", lazy (
              let rerun = primaryDocuments "bbb" |> List.filter (fun (name, _) -> name <> "S7-c32.json")

              match BenchReportRender.renderDocuments (Some "abc123") (reportDocuments "abc123") (Some "bbb") rerun reportParity with
              | Error message -> (BenchJson.containsOrdinal message "S7 c=32 primary macro"), message
              | Ok _ -> false, "accepted a re-run set without S7 c=32")
          "bench.report-rerun-ignores-variants", lazy (
              let rerun =
                  (primaryDocuments "bbb")
                  @ [ ("S1-c2-extra.json", reportMacro "bbb" "S1" 2 false "sweep") ]

              match BenchReportRender.renderDocuments (Some "abc123") (reportDocuments "abc123") (Some "bbb") rerun reportParity with
              | Error message -> false, message
              | Ok rendered -> (BenchJson.containsOrdinal rendered "Re-run selection: commit `bbb`"), "selected")
          "bench.parity-analyze", lazy (
              let cell (text: string) : EvidenceResults.MdCell = { Text = text; Links = []; Codes = [] }

              let row : EvidenceResults.MdRow =
                  { Line = 12
                    StatusWord = ""
                    Cells = [ cell "POST /v1/messages"; cell "src/x.ts"; cell "Messages"; cell "P1 (D4)"; cell "0001 0024 0099" ] }

              let table : EvidenceResults.MdTable =
                  { Line = 10
                    Section = "HTTP routes"
                    SectionLevel = 2
                    SectionLine = 1
                    HeaderLine = 11
                    Header = [ "Surface"; "ghc-proxy source"; "ghcp slice"; "Pri"; "Goal" ]
                    Rows = [ row ] }

              let file : EvidenceResults.MdFile =
                  { Path = BenchParity.MatrixPath
                    Headings = []
                    Paragraphs = []
                    Tables = [ table ]
                    Links = []
                    StatusWord = "" }

              let goals = Map.ofList [ "0001", "Done"; "0024", "Ready" ]
              let result = BenchParity.analyze goals file
              let rules = result.Findings |> List.map (fun finding -> finding.Rule)

              (result.Rows.Length = 1
               && rules |> List.contains "PARITY.goal-not-accepted"
               && rules |> List.contains "PARITY.goal-unresolved"
               && not (result.Rows.Head.Goals |> List.exists (fun goal -> goal.Id = "0099"))),
              sprintf "rows=%d findings=%A" result.Rows.Length rules)
          "bench.parity-complete", lazy (
              match BenchParity.load root with
              | Error message -> false, message
              | Ok table ->
                  let goals = table.Rows |> List.collect (fun row -> row.Goals) |> List.distinctBy (fun goal -> goal.Id)

                  (table.Accepted
                   && table.Rows.Length >= 100
                   && not goals.IsEmpty
                   && goals |> List.forall (fun goal -> String.Equals(goal.Status, "Done", StringComparison.Ordinal))),
                  BenchParity.summary table)
          "bench.headline-rerun", lazy (
              let documents = [ ("S1-c1.json", reportMacro "abc123" "S1" 1 false "primary") ]
              let cells = BenchHeadline.cells documents
              let inside = BenchHeadline.compare cells cells

              let outside =
                  BenchHeadline.compare cells (cells |> List.map (fun cell -> { cell with Estimate = cell.Lower - 1.0 }))

              let limited = inside |> List.filter (fun verdict -> verdict.FloorLimited)

              let comparable (verdict: BenchHeadline.RerunVerdict) =
                  not verdict.FloorLimited
                  && not (Double.IsNaN verdict.Estimate)
                  && not (Double.IsNaN verdict.Lower)
                  && not (Double.IsNaN verdict.Upper)

              (not cells.IsEmpty
               && not limited.IsEmpty
               && limited |> List.forall (fun verdict -> not verdict.Inside)
               && inside |> List.filter comparable |> List.forall (fun verdict -> verdict.Inside)
               && outside |> List.filter comparable |> List.forall (fun verdict -> not verdict.Inside)),
              sprintf "cells=%d inside=%d outside=%d floor-limited=%d" cells.Length inside.Length outside.Length limited.Length)
          "bench.macro-summary", lazy (
              use stream = new MemoryStream()
              do
                  use writer = new Utf8JsonWriter(stream)
                  writer.WriteStartObject()
                  let latency = ResizeArray<float[]>([| [| 10.0; 20.0; 30.0 |]; [| 12.0; 22.0; 32.0 |] |])
                  BenchMacro.writeSampleSummary writer latency (ResizeArray<float[]>()) (ResizeArray<float[]>())
                  writer.WriteEndObject()
              use document = JsonDocument.Parse(stream.ToArray())
              let root = document.RootElement
              let p50 = root.GetProperty("intervals").GetProperty("latency_p50")
              let mutable mutableView = Unchecked.defaultof<JsonElement>

              (not (root.TryGetProperty("repetitions", &mutableView))
               && not (root.GetProperty("intervals").TryGetProperty("ttfb_p50", &mutableView))
               && root.GetProperty("samples").GetProperty("latency").GetInt32() = 6
               && p50.GetProperty("lower").GetDouble() <= p50.GetProperty("estimate").GetDouble()
               && p50.GetProperty("estimate").GetDouble() <= p50.GetProperty("upper").GetDouble()),
              sprintf "digest=%s" (root.GetProperty("samples").GetProperty("digest").GetString()))
          "bench.macro-digest", lazy (
              let latency = ResizeArray<float[]>([| [| 1.0; 2.5 |]; [| 3.0 |] |])
              let first = BenchMacro.sampleDigest latency (ResizeArray<float[]>()) (ResizeArray<float[]>())
              let again = BenchMacro.sampleDigest latency (ResizeArray<float[]>()) (ResizeArray<float[]>())
              let changed =
                  BenchMacro.sampleDigest (ResizeArray<float[]>([| [| 1.0; 2.501 |]; [| 3.0 |] |])) (ResizeArray<float[]>()) (ResizeArray<float[]>())

              (first = again && first <> changed && first.Length = 64), first)
          "bench.report-v3-interval", lazy (
              use document =
                  JsonDocument.Parse """{"intervals":{"latency_p50":{"estimate":123.456,"lower":100.0,"upper":150.0}}}"""

              let cell = BenchReport.sampleCell 0.5 "repetitions" document.RootElement
              (cell = "123.46 [100.00, 150.00]"), cell)
          "bench.headline-v3-ttfb", lazy (
              let json =
                  """{"kind":"macro","scenario":"S2","concurrency":1,"mode":"stream","comparisons":{"node":{"ratio_p50":{"estimate":2.0,"lower":1.5,"upper":2.5},"ttfb_ratio_p50":{"estimate":5.5,"lower":5.0,"upper":6.0}}}}"""

              let cell =
                  BenchHeadline.cells [ ("S2-c1.json", json) ]
                  |> List.tryFind (fun candidate -> candidate.Metric = "TTFB p50" && candidate.Runtime = "node")

              match cell with
              | Some value -> value.Estimate = 5.5 && value.Lower = 5.0 && value.Upper = 6.0, sprintf "%A" value
              | None -> false, "no TTFB cell")
          "bench.compare-summary-equivalence", lazy (
              // A schema v3 summary row carries the same overhead intervals the v2 bootstrap recomputes, so the
              // rendered comparison must be identical for raw, summary and mixed input pairs.
              let directory = Path.Combine(root, "bench", "fixtures", "compare")
              let compare (before: string) (after: string) = BenchCompare.run (Path.Combine(directory, before)) (Path.Combine(directory, after))
              let lastLine (lines: string list) = if lines.IsEmpty then "" else List.last lines
              let temporary = Path.Combine(Path.GetTempPath(), "ghcp-compare-v3-" + Guid.NewGuid().ToString("N"))

              try
                  Directory.CreateDirectory temporary |> ignore

                  let summarize (source: string) (target: string) : string =
                      use document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, source)))
                      let summary = document.RootElement
                      let property (element: JsonElement) (name: string) = element.GetProperty(name)

                      let arrays (name: string) : float[][] =
                          property (property summary "targets") name
                          |> fun element -> property element "repetitions"
                          |> fun element ->
                              element.EnumerateArray()
                              |> Seq.map (fun repetition ->
                                  repetition.EnumerateArray() |> Seq.map (fun sample -> sample.GetDouble()) |> Array.ofSeq)
                              |> Seq.toArray

                      let direct = arrays "direct"
                      let proxied = arrays "ghcp"
                      let intervals = BenchStatistics.overheadIntervals [| 0.5; 0.99 |] 10000 20260102 direct proxied

                      let number (value: float) : string =
                          if Double.IsFinite value then value.ToString("R", CultureInfo.InvariantCulture) else "null"

                      let interval (value: BenchStatistics.Interval) : string =
                          sprintf """{"estimate":%s,"lower":%s,"upper":%s}""" (number value.Estimate) (number value.Lower) (number value.Upper)

                      let gc =
                          match BenchJson.tryProperty "gc" summary with
                          | Some value ->
                              sprintf
                                  """"gc":{"count":%s,"requests":%s},"""
                                  (value.GetProperty("count").GetRawText())
                                  (value.GetProperty("requests").GetRawText())
                          | None -> ""

                      let text =
                          sprintf
                              """{"schema_version":3,"kind":"macro","comparisons":{"ghcp":{"p50":%s,"p99":%s}},"floor_us":%s,%s"baseline_overhead_us":{"p50":%s},"targets":{}}"""
                              (interval intervals[0])
                              (interval intervals[1])
                              (number (BenchStatistics.resolutionFloor direct))
                              gc
                              (match BenchJson.tryProperty "baseline_overhead_us" summary with
                               | Some value -> value.GetProperty("p50").GetRawText()
                               | None -> "null")

                      let path = Path.Combine(temporary, target)
                      File.WriteAllText(path, text)
                      path

                  let raw = compare "before-regression.json" "after-regression.json"
                  let summary = compare (summarize "before-regression.json" "before-summary.json") (summarize "after-regression.json" "after-summary.json")
                  let mixed = compare (summarize "before-regression.json" "before-mixed.json") "after-regression.json"
                  let stableRaw = compare "before-stable.json" "after-stable.json"
                  let stableSummary = compare (summarize "before-stable.json" "before-stable-summary.json") (summarize "after-stable.json" "after-stable-summary.json")

                  (raw.Lines = summary.Lines
                   && raw.Lines = mixed.Lines
                   && raw.Regression = summary.Regression
                   && stableRaw.Lines = stableSummary.Lines
                   && stableRaw.Regression = stableSummary.Regression),
                  sprintf "raw=%s summary=%s mixed=%s stable=%s" (lastLine raw.Lines) (lastLine summary.Lines) (lastLine mixed.Lines) (lastLine stableSummary.Lines)
              finally
                  try
                      Directory.Delete(temporary, recursive = true)
                  with _ ->
                      ())
        ]
