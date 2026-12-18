namespace Ghcp.Harness

module BenchMicro =

    open System
    open System.IO
    open System.Text.Json

    let private project = "bench/Ghcp.Benchmarks/Ghcp.Benchmarks.csproj"

    let private resultsDirectory (root: string) : string =
        Path.Combine(root, "BenchmarkDotNet.Artifacts", "results")

    /// Goal 0005b B3: bytes allocated per operation, measured with `--job short` on the implementation
    /// host. A `Dry` job reports first-call costs and runs no assertions, so only real runs are judged.
    type AllocationThreshold =
        { Case: string
          Benchmark: string
          LimitBytes: int }

    let thresholds : AllocationThreshold list =
        [ { Case = "micro.s1-request-allocation"
            Benchmark = "Ghcp.Benchmarks.JsonStreamRewriterBenchmarks.S1RequestThroughFullPlan"
            LimitBytes = 4096 }
          { Case = "micro.s2-chunk-allocation"
            Benchmark = "Ghcp.Benchmarks.JsonStreamRewriterBenchmarks.S2ChunkProjection"
            LimitBytes = 256 } ]

    let private jobParameter (job: string option) : Result<string option, string> =
        match job with
        | None -> Ok None
        | Some value ->
            match value.Trim().ToLowerInvariant() with
            | "dry" -> Ok(Some "dry")
            | "short" -> Ok(Some "short")
            | "default" -> Ok None
            | other -> Error(sprintf "unknown --job '%s' (expected dry, short or default)" other)

    /// Bytes allocated per operation for every benchmark the run reported, keyed by `FullName`. A repeated
    /// benchmark keeps the largest reading so a stale or duplicated report cannot hide a regression.
    let private allocations (directory: string) : Map<string, int> =
        let readings = System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal)

        if Directory.Exists directory then
            for path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly) do
                try
                    use document = JsonDocument.Parse(File.ReadAllText path)

                    match document.RootElement.TryGetProperty "Benchmarks" with
                    | true, benchmarks when benchmarks.ValueKind = JsonValueKind.Array ->
                        for benchmark in benchmarks.EnumerateArray() do
                            let name =
                                match benchmark.TryGetProperty "FullName" with
                                | true, value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
                                | _ -> None

                            let allocated =
                                match benchmark.TryGetProperty "Memory" with
                                | true, memory ->
                                    match memory.TryGetProperty "BytesAllocatedPerOperation" with
                                    | true, value when value.ValueKind = JsonValueKind.Number -> Some(value.GetInt32())
                                    | _ -> None
                                | _ -> None

                            match name, allocated with
                            | Some benchmarkName, Some bytes ->
                                readings[benchmarkName] <-
                                    match readings.TryGetValue benchmarkName with
                                    | true, existing -> Math.Max(existing, bytes)
                                    | _ -> bytes
                            | _ -> ()
                    | _ -> ()
                with _ ->
                    // Only the threshold benchmarks are read, and a missing row fails below.
                    ()

        readings |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq

    type Verdict =
        { Lines: string list
          ExitCode: int }

    let judge (jobName: string option) (filter: string option) (measured: Map<string, int>) : Verdict =
        let enforced = jobName <> Some "dry"

        let wholeSuite =
            match filter with
            | None -> true
            | Some value -> String.IsNullOrWhiteSpace value || value.Trim() = "*"

        let mutable failed = 0
        let mutable measuredThresholds = 0
        let lines = ResizeArray<string>()

        let write line = lines.Add line

        for threshold in thresholds do
            match Map.tryFind threshold.Benchmark measured with
            | Some bytes ->
                measuredThresholds <- measuredThresholds + 1

                if enforced then
                    let withinLimit = bytes <= threshold.LimitBytes

                    if not withinLimit then
                        failed <- failed + 1

                    write (
                        sprintf
                            "%s %s (%d B %s %d B)"
                            (if withinLimit then "PASS" else "FAIL")
                            threshold.Case
                            bytes
                            (if withinLimit then "<=" else ">")
                            threshold.LimitBytes
                    )
                else
                    write (
                        sprintf "  %s: %d B (dry job: thresholds are enforced with --job short)" threshold.Case bytes
                    )
            | None when wholeSuite ->
                if enforced then
                    failed <- failed + 1
                    write (sprintf "FAIL %s (no allocation row for %s)" threshold.Case threshold.Benchmark)
                else
                    write (sprintf "SKIP %s (no allocation row)" threshold.Case)
            | None -> write (sprintf "SKIP %s (filtered out)" threshold.Case)

        if measuredThresholds = 0 then
            failed <- failed + 1
            write (
                match filter with
                | Some value -> sprintf "FAIL micro.filter-empty (no threshold benchmark row matched filter '%s')" value
                | None -> "FAIL micro.filter-empty (no threshold benchmark row was reported)"
            )

        if failed = 0 then
            write "BENCH-MICRO: PASS"
        else
            write "BENCH-MICRO: FAIL"

        { Lines = List.ofSeq lines
          ExitCode = if failed = 0 then 0 else 1 }

    let private verdict (jobName: string option) (filter: string option) (directory: string) : int =
        let outcome = judge jobName filter (allocations directory)

        for line in outcome.Lines do
            Console.Out.WriteLine line

        outcome.ExitCode

    /// Runs the BenchmarkDotNet suite from the repo root and forwards its exit code.
    let run (root: string) (filter: string option) (job: string option) : int =
        match jobParameter job with
        | Error message ->
            Console.Error.WriteLine("bench micro: " + message)
            2
        | Ok jobName ->
            let filterArgument =
                filter
                |> Option.filter (fun value -> not (String.IsNullOrWhiteSpace value))
                |> Option.defaultValue "*"

            let arguments =
                [ "run"
                  "--project"
                  project
                  "-c"
                  "Release"
                  "--"
                  "--filter"
                  filterArgument
                  "--exporters"
                  "json" ]
                @ (match jobName with
                   | Some name -> [ "--job"; name ]
                   | None -> [])

            // The exporter output is the only source of the allocation numbers, so a previous run's
            // reports must not be read as this run's.
            let directory = resultsDirectory root
            if Directory.Exists directory then
                Directory.Delete(directory, recursive = true)

            // Inherits the parent environment unchanged. A benchmark host that cannot reach the audit feed
            // passes NuGetAudit=false itself; committing that workaround would switch the audit off in CI too.
            let result =
                Proc.runCapture
                    root
                    []
                    (Some(TimeSpan.FromMinutes 60.0))
                    "dotnet"
                    arguments

            if not (String.IsNullOrEmpty result.Stdout) then
                Console.Out.Write result.Stdout

            if not (String.IsNullOrEmpty result.Stderr) then
                Console.Error.Write result.Stderr

            if result.ExitCode <> 0 then
                // BenchmarkDotNet fails the run when a benchmark throws, so the allocation rows never
                // exist; name both cases instead of leaving the failure without a citable verdict.
                for threshold in thresholds do
                    Console.Out.WriteLine(
                        sprintf "FAIL %s (the benchmark run exited %d)" threshold.Case result.ExitCode
                    )

                Console.Out.WriteLine "BENCH-MICRO: FAIL"
                1
            else
                verdict jobName filter directory
