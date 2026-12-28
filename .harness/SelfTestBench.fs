namespace Ghcp.Harness

module SelfTestBench =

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
              let rendered = BenchReport.render [ "m.json", macroJson ]
              let checks =
                  [ BenchJson.containsOrdinal rendered ">= 0.02x (floor-limited)"
                    BenchJson.containsOrdinal rendered "target not met"
                    BenchJson.containsOrdinal rendered "n/a (insufficient samples (2 requests < 20))"
                    BenchJson.containsOrdinal rendered "node n/a (pipe-buffered)"
                    BenchJson.containsOrdinal rendered "bun n/a (no stable GC source)" ]
              checks |> List.forall id, sprintf "checks=%A" checks) ]
