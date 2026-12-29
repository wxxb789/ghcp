namespace Ghcp.Harness

/// Orchestration and rendering half of `bench profile`: run the cells, write the diagnostic JSON and
/// print the ranking. Split from `BenchProfile.fs` so both files stay under the 800-line cap.
module BenchProfileRun =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open BenchProfile

    let private writeNumberOrNull (writer: Utf8JsonWriter) (name: string) (value: float) : unit =
        if finite value then writer.WriteNumber(name, round3 value) else writer.WriteNull name

    let private writeMeasure (writer: Utf8JsonWriter) (measure: TargetMeasure) : unit =
        writer.WriteStartObject measure.Name
        writer.WriteNumber("requests", measure.Requests)
        writer.WriteNumber("errors", measure.Errors)
        writeNumberOrNull writer "mean_us" measure.MeanUs
        writeNumberOrNull writer "p50_us" measure.P50Us
        writeNumberOrNull writer "p90_us" measure.P90Us
        writeNumberOrNull writer "p99_us" measure.P99Us
        writeNumberOrNull writer "p999_us" measure.P999Us
        writeNumberOrNull writer "ttfb_p50_us" measure.TtfbP50Us
        writeNumberOrNull writer "event_p99_us" measure.EventP99Us
        writeNumberOrNull writer "event_overhead_p99_us" measure.EventOverheadP99Us
        writeNumberOrNull writer "cpu_us_per_request" measure.CpuUsPerRequest
        writeNumberOrNull writer "cpu_share_of_p50_percent" measure.CpuShareP50
        writeNumberOrNull writer "allocated_bytes_per_request" measure.AllocBytesPerRequest
        writeNumberOrNull writer "gc_per_thousand_requests" measure.GcPerThousandRequests
        writeNumberOrNull writer "gc_pause_ms_per_100k_requests" measure.GcPauseMsPer100k
        writer.WriteNumber("gc_gen0", measure.Gen0)
        writer.WriteNumber("gc_gen1", measure.Gen1)
        writer.WriteNumber("gc_gen2", measure.Gen2)
        match measure.RssIdleBytes with
        | Some value -> writer.WriteNumber("rss_idle_bytes", value)
        | None -> writer.WriteNull "rss_idle_bytes"
        match measure.RssFinalBytes with
        | Some value -> writer.WriteNumber("rss_final_bytes", value)
        | None -> writer.WriteNull "rss_final_bytes"
        writer.WriteEndObject()

    let writeJson
        (root: string)
        (options: ProfileOptions)
        (runtimes: Map<string, string>)
        (cells: CellReport list)
        (fits: (int * FitReport) list)
        (decompositions: Decomposition list)
        (path: string)
        : unit =
        let directory = Path.GetDirectoryName path
        if not (String.IsNullOrEmpty directory) then
            Directory.CreateDirectory directory |> ignore
        use stream = new MemoryStream()
        do
            let mutable writerOptions = JsonWriterOptions()
            writerOptions.Indented <- true
            use writer = new Utf8JsonWriter(stream, writerOptions)
            writer.WriteStartObject()
            writer.WriteNumber("schema_version", 1)
            writer.WriteString("kind", "profile")
            writer.WriteStartObject "source"
            writer.WriteString("commit", Repo.headSha root)
            writer.WriteBoolean("dirty", Repo.isDirty root)
            writer.WriteEndObject()
            writer.WriteString("runtime_identifier", Host.hostRuntimeIdentifier ())
            writer.WriteString("machine", Host.machineLabel())
            writer.WriteString("os", Host.osLabel())
            writer.WriteNumber("logical_cores", Host.logicalCores())
            writer.WriteString("dotnet_version", Environment.Version.ToString())
            match options.Label with
            | Some value -> writer.WriteString("label", value)
            | None -> ()
            writer.WriteStartObject "runtimes"
            for (name, version) in runtimes |> Map.toSeq |> Seq.sortBy fst do
                writer.WriteString(name, version)
            writer.WriteEndObject()
            writer.WriteStartObject "settings"
            writer.WriteNumber("duration_seconds", round3 options.DurationSeconds)
            writer.WriteNumber("warmup_seconds", round3 options.WarmupSeconds)
            writer.WriteNumber("repetitions", options.Repetitions)
            writer.WriteNumber("inter_event_ms", options.InterEventMs)
            writer.WriteBoolean("stamp_events", options.StampEvents || options.InterEventMs > 0)
            writer.WriteNumber("proxy_cores", options.ProxyCores)
            writer.WriteStartArray "targets"
            for target in options.Targets do
                writer.WriteStringValue target
            writer.WriteEndArray()
            writer.WriteEndObject()
            writer.WriteStartArray "cells"
            for cell in cells do
                writer.WriteStartObject()
                writer.WriteString("scenario", cell.Scenario)
                writer.WriteString("mode", cell.Mode)
                writer.WriteNumber("concurrency", cell.Concurrency)
                writer.WriteNumber("request_bytes", cell.RequestBytes)
                writer.WriteStartObject "targets"
                for measure in cell.Measures do
                    writeMeasure writer measure
                for (name, reason) in cell.Unavailable do
                    writer.WriteStartObject name
                    writer.WriteString("status", "n/a")
                    writer.WriteString("reason", reason)
                    writer.WriteEndObject()
                writer.WriteEndObject()
                writer.WriteStartObject "overhead_us"
                let requestCount (name: string) : int =
                    cell.Measures
                    |> List.tryFind (fun measure -> measure.Name = name)
                    |> Option.map (fun measure -> measure.Requests)
                    |> Option.defaultValue 0
                let insufficientEntry (name: string) (minimum: int) : unit =
                    writer.WriteStartObject name
                    writer.WriteString("status", "n/a")
                    writer.WriteBoolean("samples_insufficient", true)
                    writer.WriteString(
                        "samples_reason",
                        sprintf "insufficient samples (%d requests < %d)" minimum BenchStatistics.MinimumRequests)
                    writer.WriteEndObject()
                for (name, p50, p99) in cell.Overheads do
                    writer.WriteStartObject name
                    writer.WriteStartObject "p50"
                    writeNumberOrNull writer "estimate" p50.Estimate
                    writeNumberOrNull writer "lower" p50.Lower
                    writeNumberOrNull writer "upper" p50.Upper
                    writer.WriteEndObject()
                    writer.WriteStartObject "p99"
                    writeNumberOrNull writer "estimate" p99.Estimate
                    writeNumberOrNull writer "lower" p99.Lower
                    writeNumberOrNull writer "upper" p99.Upper
                    writer.WriteEndObject()
                    writer.WriteEndObject()
                for measure in cell.Measures do
                    if measure.Name <> "direct"
                       && not (cell.Overheads |> List.exists (fun (name, _, _) -> name = measure.Name)) then
                        insufficientEntry measure.Name (min measure.Requests (requestCount "direct"))
                writer.WriteEndObject()
                writer.WriteStartObject "ratio_p50"
                for (name, p50, p99) in cell.Ratios do
                    writer.WriteStartObject name
                    writeNumberOrNull writer "p50_estimate" p50.Estimate
                    writeNumberOrNull writer "p50_lower" p50.Lower
                    writeNumberOrNull writer "p50_upper" p50.Upper
                    writeNumberOrNull writer "p99_estimate" p99.Estimate
                    writer.WriteEndObject()
                for measure in cell.Measures do
                    if measure.Name <> "direct"
                       && measure.Name <> "ghcp"
                       && not (cell.Ratios |> List.exists (fun (name, _, _) -> name = measure.Name)) then
                        insufficientEntry measure.Name (min measure.Requests (requestCount "ghcp"))
                writer.WriteEndObject()
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteStartArray "fixed_and_per_byte"
            for (concurrency, fit) in fits do
                writer.WriteStartObject()
                writer.WriteNumber("concurrency", concurrency)
                writeNumberOrNull writer "fixed_us" fit.FixedUs
                writeNumberOrNull writer "us_per_kb" fit.UsPerKb
                writeNumberOrNull writer "r2" fit.R2
                writer.WriteNumber("points", fit.Points)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteStartArray "fixed_and_per_byte_cpu_alloc"
            for item in decompositions do
                writer.WriteStartObject()
                writer.WriteString("mode", item.Mode)
                writer.WriteNumber("concurrency", item.Concurrency)
                writeNumberOrNull writer "cpu_fixed_us" item.CpuFixedUs
                writeNumberOrNull writer "cpu_ns_per_byte" item.CpuNsPerByte
                writeNumberOrNull writer "alloc_fixed_bytes" item.AllocFixedBytes
                writeNumberOrNull writer "alloc_bytes_per_byte" item.AllocPerByte
                writeNumberOrNull writer "r2" item.R2
                writer.WriteNumber("points", item.Points)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteEndObject()
        File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()) + "\n")

    let summarize
        (cells: CellReport list)
        (fits: (int * FitReport) list)
        (decompositions: Decomposition list)
        (lines: ResizeArray<string>)
        : bool =
        for item in decompositions do
            lines.Add(
                sprintf
                    "DECOMP %s c=%d (n=%d, r2 %.3f): cpu = %.1f us fixed + %.2f ns/B; alloc = %.0f B fixed + %.2f B/B"
                    item.Mode
                    item.Concurrency
                    item.Points
                    item.R2
                    item.CpuFixedUs
                    item.CpuNsPerByte
                    item.AllocFixedBytes
                    item.AllocPerByte)
        for (concurrency, fit) in fits do
            lines.Add(
                sprintf
                    "FIT c=%d (all cells; stream paths add per-event cost, so r2 < 1 is expected): overhead_p50 = %.1f us fixed + %.2f us/KB, r2 %.3f, n=%d"
                    concurrency
                    fit.FixedUs
                    fit.UsPerKb
                    fit.R2
                    fit.Points)
        let ranked =
            cells
            |> List.choose (fun cell ->
                overheadOf cell "ghcp"
                |> Option.map (fun interval -> cell, interval.Estimate))
            |> List.sortByDescending snd
        if not ranked.IsEmpty then
            lines.Add("RANKED proxy-owned latency (ghcp overhead p50, us):")
            for (cell, overhead) in ranked do
                lines.Add(
                    sprintf
                        "  %s c=%d %d B: %.1f us (%.2f us/KB)"
                        cell.Scenario
                        cell.Concurrency
                        cell.RequestBytes
                        overhead
                        (if cell.RequestBytes > 0 then overhead / (float cell.RequestBytes / 1024.0) else nan))
        let rankedCpu =
            cells
            |> List.choose (fun cell ->
                cell.Measures
                |> List.tryFind (fun measure -> measure.Name = "ghcp" && finite measure.CpuUsPerRequest && measure.Requests > 0)
                |> Option.map (fun measure -> cell, measure))
            |> List.sortByDescending (fun (_, measure) -> measure.CpuUsPerRequest)
        if not rankedCpu.IsEmpty then
            lines.Add("RANKED ghcp CPU per request (us):")
            for (cell, measure) in rankedCpu do
                lines.Add(
                    sprintf
                        "  %s c=%d: %.1f us/req, %.0f B/req"
                        cell.Scenario
                        cell.Concurrency
                        measure.CpuUsPerRequest
                        measure.AllocBytesPerRequest)
        cells
        |> List.forall (fun cell ->
            cell.Measures |> List.forall (fun measure -> cellPassed measure.Requests measure.Errors))

    let defaultJsonPath (root: string) (dirty: bool) : string =
        let fileName =
            sprintf
                "%s-%s%s-%s-profile.json"
                (DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                (Repo.shortSha root)
                (if dirty then "-dirty" else "")
                (Host.machineLabel())
        Path.Combine(root, "artifacts", "bench-profile", fileName)

    let run (root: string) (options: ProfileOptions) : ProfileOutcome =
        match validateOptions options with
        | Ok() -> ()
        | Error message -> failwith message
        let scenarios = BenchEquivalence.loadScenarios root
        let scenarioIds = scenarios |> List.map (fun scenario -> scenario.Id)
        let requestedScenarios =
            if options.Scenarios = [ "all" ] then scenarioIds else options.Scenarios
        for id in requestedScenarios do
            if not (List.contains id scenarioIds) then
                failwithf "unknown scenario: %s" id
        let selectedScenarios =
            scenarios |> List.filter (fun scenario -> List.contains scenario.Id requestedScenarios)
        let requestedTargets =
            if List.contains "all" options.Targets then
                [ "direct"; "ghcp"; "node"; "bun" ]
            else
                options.Targets |> List.distinct
        if requestedTargets |> List.exists (fun name -> name = "node" || name = "bun") then
            if not (BenchBaseline.isInstalled root) then
                failwith "ghc-proxy baseline is not installed; run `build.fsx bench baseline-setup`"
        let maxConcurrency = options.Concurrency |> List.max
        let queueConcurrency =
            match options.QueueConcurrency with
            | Some value -> value
            | None -> maxConcurrency
        let artifacts = BenchProcesses.loadArtifacts root options.SkipPublish
        let runtimes = BenchProcesses.runtimeVersions root
        let effectiveOptions = { options with Targets = requestedTargets }
        let lines = ResizeArray<string>()
        let cells = ResizeArray<CellReport>()
        for scenario in selectedScenarios do
            for concurrency in options.Concurrency do
                cells.Add(runCell root artifacts effectiveOptions scenario concurrency queueConcurrency runtimes lines)
        let fits =
            options.Concurrency
            |> List.map (fun concurrency ->
                let points =
                    cells
                    |> Seq.filter (fun cell -> cell.Concurrency = concurrency)
                    |> Seq.choose (fun cell ->
                        overheadOf cell "ghcp" |> Option.map (fun interval -> cell.RequestBytes, interval.Estimate))
                    |> List.ofSeq
                concurrency, fitFixedAndPerByte points)
            |> List.choose (fun (concurrency, fit) -> fit |> Option.map (fun value -> concurrency, value))
        let cellList = List.ofSeq cells
        let decompositions =
            [ for mode in cellList |> List.map (fun cell -> cell.Mode) |> List.distinct do
                for concurrency in options.Concurrency do
                    match decompose cellList mode concurrency with
                    | Some item -> yield item
                    | None -> () ]
        let passed = summarize cellList fits decompositions lines
        let path =
            match options.Json with
            | Some value -> Path.GetFullPath(value, root)
            | None -> defaultJsonPath root (Repo.isDirty root)
        writeJson root effectiveOptions runtimes cellList fits decompositions path
        lines.Add("profile json: " + Path.GetRelativePath(root, path))
        { Passed = passed
          Lines = List.ofSeq lines
          JsonPath = Some path }
