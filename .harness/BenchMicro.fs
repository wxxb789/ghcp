namespace Ghcp.Harness

module BenchMicro =

    open System
    open System.IO
    open System.Text.Json

    let private project = "bench/Ghcp.Benchmarks/Ghcp.Benchmarks.csproj"

    /// Goal 0005b B3: bytes allocated per operation, measured with `--job short` on the implementation
    /// host. A `dry` job reports first-call costs without applying the allocation limit.
    type AllocationThreshold =
        { Case: string
          Benchmark: string
          LimitBytes: int }

    /// One benchmark row from a BenchmarkDotNet JSON export. `BytesAllocatedPerOperation = null`
    /// means the benchmark itself failed, which must never be mistaken for a missing or passing row.
    type AllocationReading =
        | Allocated of int64
        | Failed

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
            let name = value.Trim()
            let matches candidate = String.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)

            if matches "dry" then Ok(Some "dry")
            elif matches "short" then Ok(Some "short")
            elif matches "default" then Ok None
            else Error(sprintf "unknown --job '%s' (expected dry, short or default)" name)

    let private parseReading (memory: JsonElement) : Result<AllocationReading, string> =
        match memory.TryGetProperty "BytesAllocatedPerOperation" with
        | false, _ -> Ok Failed
        | true, value ->
            match value.ValueKind with
            | JsonValueKind.Null -> Ok Failed
            | JsonValueKind.Number ->
                match value.TryGetInt64() with
                | true, bytes when bytes < 0L -> Error "BytesAllocatedPerOperation is negative"
                | true, bytes -> Ok(Allocated bytes)
                | _ ->
                    match value.TryGetDecimal() with
                    | true, number when number < 0M -> Error "BytesAllocatedPerOperation is negative"
                    | true, number when number <= decimal Int64.MaxValue ->
                        Ok(Allocated(int64 (Decimal.Ceiling number)))
                    | _ -> Error "BytesAllocatedPerOperation exceeds Int64.MaxValue"
            | _ -> Ok Failed

    let private mergeReading (left: AllocationReading) (right: AllocationReading) : AllocationReading =
        match left, right with
        | Failed, _
        | _, Failed -> Failed
        | Allocated first, Allocated second -> Allocated(max first second)

    /// Reads one BenchmarkDotNet JSON export. `BytesAllocatedPerOperation = null` marks a failed
    /// benchmark; fractional numbers round up; malformed JSON is an error, never a silent drop.
    let parseReport (text: string) : Result<Map<string, AllocationReading>, string> =
        try
            use document = JsonDocument.Parse text

            let root = document.RootElement
            let benchmarks =
                if root.ValueKind = JsonValueKind.Object then root.TryGetProperty "Benchmarks"
                else false, Unchecked.defaultof<JsonElement>

            match benchmarks with
            | false, _ -> Error "the report has no Benchmarks array"
            | true, benchmarks when benchmarks.ValueKind = JsonValueKind.Array ->
                let readings =
                    System.Collections.Generic.Dictionary<string, AllocationReading>(StringComparer.Ordinal)

                let mutable error: string option = None

                for benchmark in benchmarks.EnumerateArray() do
                    if error.IsNone then
                        let name =
                            if benchmark.ValueKind = JsonValueKind.Object then benchmark.TryGetProperty "FullName"
                            else false, Unchecked.defaultof<JsonElement>

                        match name with
                        | true, name when name.ValueKind = JsonValueKind.String ->
                            let benchmarkName = name.GetString()

                            if String.IsNullOrWhiteSpace benchmarkName then
                                error <- Some "a benchmark row has no string FullName"
                            else
                                let allocated =
                                    match benchmark.TryGetProperty "Statistics" with
                                    | true, statistics when statistics.ValueKind = JsonValueKind.Null -> Ok Failed
                                    | _ ->
                                        match benchmark.TryGetProperty "Memory" with
                                        | true, memory when memory.ValueKind = JsonValueKind.Object -> parseReading memory
                                        | _ -> Ok Failed

                                match allocated with
                                | Error message -> error <- Some message
                                | Ok reading ->
                                    readings[benchmarkName] <-
                                        match readings.TryGetValue benchmarkName with
                                        | true, existing -> mergeReading existing reading
                                        | _ -> reading
                        | _ -> error <- Some "a benchmark row has no string FullName"

                match error with
                | Some message -> Error message
                | None -> Ok(readings |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq)
            | true, _ -> Error "Benchmarks is not an array"
        with :? JsonException as error ->
            Error error.Message

    /// Bytes allocated per operation for every benchmark the run reported, keyed by `FullName`. A repeated
    /// benchmark keeps the largest reading so a stale or duplicated report cannot hide a regression.
    let private allocations (directory: string) : Result<Map<string, AllocationReading>, string> =
        if not (Directory.Exists directory) then
            Ok Map.empty
        else
            let files =
                Directory.EnumerateFiles(directory, "*-report-full-compressed.json", SearchOption.TopDirectoryOnly)
                |> Seq.sort

            let readings =
                System.Collections.Generic.Dictionary<string, AllocationReading>(StringComparer.Ordinal)

            let mutable error: string option = None

            for path in files do
                if error.IsNone then
                    match parseReport (File.ReadAllText path) with
                    | Error message -> error <- Some(sprintf "%s: %s" (Path.GetFileName path) message)
                    | Ok parsed ->
                        for pair in parsed do
                            readings[pair.Key] <-
                                match readings.TryGetValue pair.Key with
                                | true, existing -> mergeReading existing pair.Value
                                | _ -> pair.Value

            match error with
            | Some message -> Error message
            | None -> Ok(readings |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq)

    type Verdict =
        { Lines: string list
          ExitCode: int }

    let judge
        (jobName: string option)
        (filter: string option)
        (selected: Set<string>)
        (readings: Map<string, AllocationReading>)
        : Verdict =
        let enforced = jobName <> Some "dry"

        let mutable failed = 0
        let lines = ResizeArray<string>()

        let write line = lines.Add line

        for threshold in thresholds do
            if not (selected.Contains threshold.Benchmark) then
                write (sprintf "SKIP %s (filtered out)" threshold.Case)
            else
                match Map.tryFind threshold.Benchmark readings with
                | Some Failed ->
                    failed <- failed + 1
                    write (sprintf "FAIL %s (benchmark failed)" threshold.Case)
                | Some(Allocated bytes) ->
                    if enforced then
                        let withinLimit = bytes <= int64 threshold.LimitBytes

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
                | None ->
                    failed <- failed + 1
                    write (sprintf "FAIL %s (no allocation row for %s)" threshold.Case threshold.Benchmark)

        for benchmarkName in selected do
            if thresholds |> List.forall (fun threshold -> threshold.Benchmark <> benchmarkName) then
                match Map.tryFind benchmarkName readings with
                | Some(Allocated _) -> ()
                | Some Failed ->
                    failed <- failed + 1
                    write (sprintf "FAIL %s (benchmark failed)" benchmarkName)
                | None ->
                    failed <- failed + 1
                    write (sprintf "FAIL %s (no benchmark row)" benchmarkName)

        if selected.IsEmpty then
            failed <- failed + 1

            write (
                match filter with
                | Some value when not (String.IsNullOrWhiteSpace value) ->
                    sprintf "FAIL micro.filter-empty (no benchmark matched filter '%s')" value
                | _ -> "FAIL micro.filter-empty (no benchmark was reported)"
            )

        if failed = 0 then
            write "BENCH-MICRO: PASS"
        else
            write "BENCH-MICRO: FAIL"

        { Lines = List.ofSeq lines
          ExitCode = if failed = 0 then 0 else 1 }

    let private readSelection (path: string) : Result<Set<string>, string> =
        if not (File.Exists path) then
            Error "the benchmark run did not export its selection"
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)
                let selected = document.RootElement

                if selected.ValueKind <> JsonValueKind.Array then
                    Error "the benchmark selection is not an array"
                else
                    let mutable names = Set.empty
                    let mutable invalid = false

                    for entry in selected.EnumerateArray() do
                        if entry.ValueKind <> JsonValueKind.String then
                            invalid <- true
                        else
                            let name = entry.GetString()
                            if String.IsNullOrWhiteSpace name then invalid <- true
                            else names <- names.Add name

                    if invalid then Error "the benchmark selection contains a row without a name"
                    else Ok names
            with :? JsonException as error ->
                Error error.Message

    let private writeVerdict (writer: TextWriter) (outcome: Verdict) : int =
        for line in outcome.Lines do
            writer.WriteLine line

        outcome.ExitCode

    let private fail (case: string) (message: string) : int =
        Console.Out.WriteLine(sprintf "FAIL micro.%s (%s)" case message)
        Console.Out.WriteLine "BENCH-MICRO: FAIL"
        1

    /// Runs the BenchmarkDotNet suite from the repo root and forwards its verdict. Each run keeps its
    /// own owner-only export directory under `artifacts/bench-micro/<run-id>/` and prints the path, so
    /// the raw JSON survives the process and concurrent runs cannot collide.
    let run (root: string) (filter: string option) (job: string option) (aot: bool) : int =
        match jobParameter job with
        | Error message ->
            Console.Error.WriteLine("bench micro: " + message)
            2
        | Ok jobName ->
            let filterArgument =
                match filter with
                | Some value when not (String.IsNullOrWhiteSpace value) -> value
                | _ -> "*"

            let relativeArtifacts = "artifacts/bench-micro/" + Guid.NewGuid().ToString("N")
            let artifacts = Path.Combine(root, relativeArtifacts)
            Repo.createPrivateDirectory artifacts

            let selectionPath = Path.Combine(artifacts, "selected-benchmarks.json")

            let arguments =
                [ "run"
                  "--project"
                  project
                  "-c"
                  "Release"
                  "-p:RestoreLockedMode=true"
                  "--"
                  "--artifacts"
                  artifacts
                  "--filter"
                  filterArgument ]
                @ (if aot then [ "--runtimes"; "nativeaot10.0" ] else [])
                @ (match jobName with
                   | Some name -> [ "--job"; name ]
                   | None -> [])

            // Pins the telemetry/nologo variables for the child; the parent environment is still inherited, so a
            // host that cannot reach the audit feed keeps its own NuGetAudit=false setting.
            let result =
                DotNet.runWithRestore
                    root
                    (("GHCP_BENCH_SELECTION_FILE", Some selectionPath) :: DotNet.environment)
                    (TimeSpan.FromMinutes 60.0)
                    project
                    "Release"
                    arguments

            if not (String.IsNullOrEmpty result.Stderr) then
                Console.Error.Write result.Stderr

            let selection = readSelection selectionPath
            let unmatched =
                match selection, filter with
                | Ok selected, Some value when result.ExitCode = 0 && selected.IsEmpty -> Some value
                | _ -> None

            // Keep stdout to the common filter diagnostic when no case matched.
            let writer = if unmatched.IsSome then Console.Error else Console.Out
            writer.WriteLine(sprintf "bench micro artifacts: %s" relativeArtifacts)
            writer.Write result.Stdout

            let runFailed () =
                let message = sprintf "the benchmark run exited %d" result.ExitCode

                match selection with
                | Ok selected when not selected.IsEmpty ->
                    for threshold in thresholds do
                        if selected.Contains threshold.Benchmark then
                            Console.Out.WriteLine(sprintf "FAIL %s (%s)" threshold.Case message)
                        else
                            Console.Out.WriteLine(sprintf "SKIP %s (filtered out)" threshold.Case)
                | _ -> ()

                fail "benchmark-run" message

            match selection with
            | Error _ when result.ExitCode <> 0 -> runFailed ()
            | Error message -> fail "report-invalid" message
            | Ok selected when result.ExitCode <> 0 && selected.IsEmpty -> runFailed ()
            | Ok selected ->
                match allocations (Path.Combine(artifacts, "results")) with
                | Error message -> fail "report-invalid" message
                | Ok readings ->
                    let outcome = judge jobName filter selected readings
                    match unmatched with
                    | Some value ->
                        writeVerdict writer outcome |> ignore
                        FilterOutcome.unmatched value
                    | None when result.ExitCode <> 0 && outcome.ExitCode = 0 -> runFailed ()
                    | None -> writeVerdict writer outcome
