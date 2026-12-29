namespace Ghcp.Harness

module SelfTestBench =

    open System
    open System.IO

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
              let macroJson =
                  """{"schema_version":2,"kind":"macro","source":{"commit":"c","dirty":false},"scenario":"S1","concurrency":1,"duration_seconds":1,"repetitions":2,"runtime_identifier":"win-x64","machine":"quiet-host","os":"Linux","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","mode":"stream","floor_us":45236.0,"comparisons":{"node":{"p50":{"estimate":742.3,"lower":1.0,"upper":2.0},"ttfb_p50":{"estimate":10.0,"lower":1.0,"upper":2.0},"event_p99":{"estimate":20.0,"lower":1.0,"upper":2.0},"ratio_p50":{"estimate":1.52,"lower":1.51,"upper":1.53},"floor_limited_p50":true,"floor_limited_ratio_p50":0.02,"target_met":false,"samples_insufficient":true,"samples_reason":"insufficient samples (2 requests < 20)"}},"targets":{"node":{"gc":{"status":"n/a","reason":"pipe-buffered"}},"bun":{}}}"""
              let input = ("m.json", macroJson)
              let rendered = BenchReport.render [ input ]
              let checks =
                  [ BenchJson.containsOrdinal rendered ">= 0.02x (floor-limited)"
                    BenchJson.containsOrdinal rendered "target not met"
                    BenchJson.containsOrdinal rendered "n/a (insufficient samples (2 requests < 20))"
                    BenchJson.containsOrdinal rendered "node n/a (pipe-buffered)"
                    BenchJson.containsOrdinal rendered "bun n/a (no stable GC source)" ]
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
              let macroJson =
                  """{"schema_version":2,"kind":"macro","source":{"commit":"abc123","dirty":false},"scenario":"S1","concurrency":1,"duration_seconds":1,"repetitions":1,"runtime_identifier":"win-x64","machine":"quiet-host","os":"Windows","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","floor_us":3.0,"targets":{"direct":{"repetitions":[[1.0]],"measured_requests":1,"errors":0,"latency_us":{"p50":1.0,"p99":1.0},"requests_per_second":100.0,"cpu":{"cpu_ms":0.0,"requests_per_cpu_second":0.0},"rss":{"idle_bytes":1,"final_bytes":2}},"ghcp":{"repetitions":[[2.0]],"measured_requests":1,"errors":0,"latency_us":{"p50":2.0,"p99":2.0},"requests_per_second":100.0,"gc":{"count":0,"requests":1,"pause_ms":0.0,"pause_ms_per_100k_requests":0.0,"allocated_bytes_per_request":10.0}},"node":{"status":"n/a","reason":"bun not installed"}},"comparisons":{"ghcp":{"p50":{"estimate":1.0,"lower":0.5,"upper":1.5},"p99":{"estimate":1.0,"lower":0.5,"upper":1.5},"ratio_p50":{"estimate":10.0,"lower":5.0,"upper":15.0},"ratio_p99":{"estimate":10.0,"lower":5.0,"upper":15.0}},"node":{"ratio_p50":{"estimate":10.0,"lower":5.0,"upper":15.0}}},"gc":{"count":0,"requests":1}}"""
              let coldJson =
                  """{"schema_version":2,"kind":"cold-start","source":{"commit":"abc123","dirty":false},"scenario":"S1","runs":2,"runtime_identifier":"win-x64","machine":"quiet-host","os":"Windows","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","targets":{"ghcp":{"runs":2,"errors":0,"samples_ms":[10.0,12.0],"p50_ms":11.0,"p95_ms":12.0,"min_ms":10.0,"max_ms":12.0},"node":{"status":"n/a","reason":"x"}}}"""
              let sizeJson =
                  """{"schema_version":2,"kind":"size","source":{"commit":"abc123","dirty":false},"runtime_identifier":"win-x64","machine":"quiet-host","os":"Windows","logical_cores":8,"dotnet_version":"10.0","fingerprint":"fp","ghcp":{"single_file_bytes":1000},"ghc_proxy":{"package_bytes":2000,"node_executable_bytes":500,"with_node_bytes":2500,"bun_executable_bytes":null,"bun_status":"n/a"},"ratios":{"package_over_ghcp":2.0}}"""
              let documents = [ "macro.json", macroJson; "cold.json", coldJson; "size.json", sizeJson ]
              let rendered = BenchReport.render documents
              let again = BenchReport.render documents
              let checks =
                  [ rendered = again
                    BenchJson.containsOrdinal rendered "## Measured vs predicted"
                    BenchJson.containsOrdinal rendered "M1 overhead"
                    BenchJson.containsOrdinal rendered "M7 binary"
                    BenchJson.containsOrdinal rendered "ratio p50 10.00x"
                    not (BenchJson.containsOrdinal rendered (Path.GetTempPath())) ]
              (checks |> List.forall id),
              sprintf "%d chars deterministic=%b checks=%A" rendered.Length (rendered = again) checks)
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
        ]
