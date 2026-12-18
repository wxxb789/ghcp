namespace Ghcp.Harness

module SelfTestBench =

    open System
    open System.Globalization
    open System.IO
    open System.Text.Json
    open System.Text.RegularExpressions

    /// The p50 line's four CI bounds, so the regression rule is checked against the numbers it printed.
    let private ciBounds (line: string) : (float * float * float * float) option =
        let matched =
            Regex.Match(
                line,
                @"before 95% CI \[(?<bl>[-\d.]+), (?<bu>[-\d.]+)\], after 95% CI \[(?<al>[-\d.]+), (?<au>[-\d.]+)\]",
                RegexOptions.CultureInvariant
            )

        if not matched.Success then
            None
        else
            let read (name: string) =
                Double.Parse(matched.Groups.[name].Value, CultureInfo.InvariantCulture)

            Some(read "bl", read "bu", read "al", read "au")

    /// Whole-output comparison against a committed rendering for the fixed seed.
    let private goldenCase
        (directory: string)
        (pair: string)
        (outcome: BenchCompare.CompareOutcome)
        : bool * string =
        let path = Path.Combine(directory, pair + ".expected.txt")

        let expected =
            if not (File.Exists path) then
                [ "(missing " + pair + ".expected.txt)" ]
            else
                File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd('\n').Split('\n')
                |> List.ofArray

        let actual = outcome.Lines
        let width = max expected.Length actual.Length

        let mismatch =
            [ 0 .. width - 1 ]
            |> List.tryPick (fun index ->
                let wanted = if index < expected.Length then expected[index] else "<missing>"
                let got = if index < actual.Length then actual[index] else "<missing>"
                if wanted = got then None else Some(sprintf "line %d expected '%s' got '%s'" (index + 1) wanted got))

        match mismatch with
        | None -> true, sprintf "%d lines match the golden rendering" actual.Length
        | Some detail -> false, detail

    /// `bench compare`, `bench report` and the capped result reader, driven from the checked-in fixtures.
    let cases (root: string) : (string * bool * string) list =
        let directory = Path.Combine(root, "bench", "fixtures", "compare")

        let compare (before: string) (after: string) =
            BenchCompare.run (Path.Combine(directory, before)) (Path.Combine(directory, after))

        let lastLine (lines: string list) = if lines.IsEmpty then "" else List.last lines

        let regression = compare "before-regression.json" "after-regression.json"
        let stable = compare "before-stable.json" "after-stable.json"
        let zeroGc = compare "before-zero-gc.json" "after-zero-gc.json"
        let overlap = compare "before-overlap.json" "after-overlap.json"

        let golden (label: string) (pair: string) (outcome: BenchCompare.CompareOutcome) : string * bool * string =
            let passed, detail = goldenCase directory pair outcome
            label, passed, detail

        let p50Line (outcome: BenchCompare.CompareOutcome) =
            outcome.Lines
            |> List.tryFind (fun line -> line.StartsWith("p50:", StringComparison.Ordinal))
            |> Option.defaultValue ""

        let rows =
            Directory.EnumerateFiles(Path.Combine(root, "bench", "results"), "*.json")
            |> Seq.sortBy Path.GetFileName
            |> Seq.map (fun path -> Path.GetFileName path, File.ReadAllText path)
            |> List.ofSeq

        let rendered = BenchReport.render rows

        let oversizedResult =
            let directory = Path.Combine(Path.GetTempPath(), "ghcp-selftest-load-" + Guid.NewGuid().ToString("N"))
            let path = Path.Combine(directory, "result.json")
            let samples = 200_000
            Directory.CreateDirectory directory |> ignore

            try
                do
                    use stream = new MemoryStream()

                    do
                        use writer = new Utf8JsonWriter(stream)
                        writer.WriteStartObject()
                        writer.WriteNumber("measured_requests", samples)
                        writer.WriteNumber("errors", 0)
                        writer.WriteStartObject("latency_us")
                        writer.WriteNumber("p50", 12.5)
                        writer.WriteNumber("p99", 41.0)
                        writer.WriteEndObject()
                        writer.WriteStartArray("samples_us")

                        for index in 0 .. samples - 1 do
                            writer.WriteNumberValue(float index / 1000.0)

                        writer.WriteEndArray()
                        writer.WriteEndObject()

                    File.WriteAllText(path, Text.Encoding.UTF8.GetString(stream.ToArray()))

                let size = FileInfo(path).Length
                use document = BenchMacro.readResultFile path
                let samplesRead = document.RootElement.GetProperty("samples_us").GetArrayLength()

                let measuredRead =
                    document.RootElement.GetProperty("measured_requests").GetInt32()

                (size > int64 Proc.MaxCaptureBytes
                 && samplesRead = samples
                 && measuredRead = samples,
                 sprintf "%d bytes (> %d capture limit), %d samples read back" size Proc.MaxCaptureBytes samplesRead)
            finally
                if Directory.Exists directory then
                    Directory.Delete(directory, recursive = true)

        let s1Threshold =
            BenchMicro.thresholds
            |> List.find (fun threshold -> threshold.Case = "micro.s1-request-allocation")

        let s2Threshold =
            BenchMicro.thresholds
            |> List.find (fun threshold -> threshold.Case = "micro.s2-chunk-allocation")

        let microFilterEmpty =
            BenchMicro.judge (Some "short") (Some "*NoSuchBenchmark*") Map.empty

        let microFilterSubset =
            BenchMicro.judge (Some "short") (Some "*S1*") (Map.empty.Add(s1Threshold.Benchmark, 100))

        let microOverLimit =
            BenchMicro.judge
                None
                None
                (Map.ofList
                    [ s1Threshold.Benchmark, s1Threshold.LimitBytes + 1
                      s2Threshold.Benchmark, 0 ])

        let microMissingRow =
            BenchMicro.judge None None (Map.empty.Add(s2Threshold.Benchmark, 0))

        let contains (outcome: BenchMicro.Verdict) (line: string) = List.contains line outcome.Lines

        let summary (outcome: BenchMicro.Verdict) = String.concat " | " outcome.Lines

        [ ("bench.compare-regression",
           regression.Regression
           && lastLine regression.Lines = "compare: regression"
           && (match ciBounds (p50Line regression) with
               | Some(_, beforeUpper, afterLower, _) -> beforeUpper < afterLower
               | None -> false),
           p50Line regression)
          ("bench.compare-stable",
           (not stable.Regression) && lastLine stable.Lines = "compare: no regression",
           lastLine stable.Lines)
          ("bench.compare-overlap",
           (not overlap.Regression)
           && lastLine overlap.Lines = "compare: no regression"
           && (p50Line overlap)
               .Contains(
                   "before 6.00 us, after 18.00 us, delta +12.00 us, threshold 5.00 us",
                   StringComparison.Ordinal
               )
           && (match ciBounds (p50Line overlap) with
               | Some(_, beforeUpper, afterLower, _) -> beforeUpper >= afterLower
               | None -> false),
           p50Line overlap)
          ("bench.compare-zero-gc",
           zeroGc.Lines
           |> List.exists (fun line -> line = "p50 ratio >= 16.00x (floor-limited)")
           && (zeroGc.Lines
               |> List.exists (fun line -> line = "0 GCs in 20000 requests; ratio >= 40.00x (floor-limited)")),
           zeroGc.Lines
           |> List.tryFind (fun line -> line.Contains("GC", StringComparison.Ordinal))
           |> Option.defaultValue "(no GC line)")
          golden "bench.compare-golden-regression" "regression" regression
          golden "bench.compare-golden-stable" "stable" stable
          golden "bench.compare-golden-zero-gc" "zero-gc" zeroGc
          golden "bench.compare-golden-overlap" "overlap" overlap
          ("bench.report-deterministic",
           rendered = BenchReport.render rows
           && rendered.Contains("bench/results/", StringComparison.Ordinal),
           sprintf "%d rows, %d chars" rows.Length rendered.Length)
          ("bench.load-result-file", fst oversizedResult, snd oversizedResult)
          ("bench.micro-filter-empty",
           microFilterEmpty.ExitCode = 1
           && contains microFilterEmpty "SKIP micro.s1-request-allocation (filtered out)"
           && contains microFilterEmpty "SKIP micro.s2-chunk-allocation (filtered out)"
           && (microFilterEmpty.Lines
               |> List.exists (fun line -> line.StartsWith("FAIL micro.filter-empty ", StringComparison.Ordinal)))
           && contains microFilterEmpty "BENCH-MICRO: FAIL",
           summary microFilterEmpty)
          ("bench.micro-filter-subset",
           microFilterSubset.ExitCode = 0
           && contains microFilterSubset "PASS micro.s1-request-allocation (100 B <= 4096 B)"
           && contains microFilterSubset "SKIP micro.s2-chunk-allocation (filtered out)"
           && contains microFilterSubset "BENCH-MICRO: PASS",
           summary microFilterSubset)
          ("bench.micro-over-limit",
           microOverLimit.ExitCode = 1
           && contains microOverLimit "FAIL micro.s1-request-allocation (4097 B > 4096 B)"
           && contains microOverLimit "PASS micro.s2-chunk-allocation (0 B <= 256 B)"
           && contains microOverLimit "BENCH-MICRO: FAIL",
           summary microOverLimit)
          ("bench.micro-missing-row",
           microMissingRow.ExitCode = 1
           && contains microMissingRow
               "FAIL micro.s1-request-allocation (no allocation row for Ghcp.Benchmarks.JsonStreamRewriterBenchmarks.S1RequestThroughFullPlan)"
           && contains microMissingRow "PASS micro.s2-chunk-allocation (0 B <= 256 B)"
           && contains microMissingRow "BENCH-MICRO: FAIL",
           summary microMissingRow) ]
