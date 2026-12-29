namespace Ghcp.Harness

/// Goal 0023 profiling pass: per-scenario attribution of proxy CPU, allocations, GC and latency
/// against the direct baseline. This command never writes under `bench/results`; it emits a
/// diagnostic JSON under `artifacts/bench-profile/` (git-ignored) and prints a ranked summary.
/// It reuses the Goal 0022 process/isolation/statistics primitives, so the measured cells are the
/// same closed-loop load as `bench macro`; the difference is the derived attribution, not new work.
module BenchProfile =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.Text
    open System.Text.Json

    type ProfileOptions =
        { Scenarios: string list
          Targets: string list
          Concurrency: int list
          DurationSeconds: float
          WarmupSeconds: float
          Repetitions: int
          InterEventMs: int
          StampEvents: bool
          ProxyCores: int
          QueueConcurrency: int option
          SkipPublish: bool
          Label: string option
          Json: string option }

    type ProfileOutcome =
        { Passed: bool
          Lines: string list
          JsonPath: string option }

    let private invariant = CultureInfo.InvariantCulture

    let private round3 (value: float) : float = Math.Round(value, 3)

    let private finite (value: float) : bool =
        not (Double.IsNaN value) && not (Double.IsInfinity value)

    let private formatInterval (interval: BenchStatistics.Interval) : string =
        if finite interval.Estimate && finite interval.Lower && finite interval.Upper then
            sprintf "%.1f [%.1f, %.1f]" interval.Estimate interval.Lower interval.Upper
        elif finite interval.Estimate then
            sprintf "%.1f [n/a]" interval.Estimate
        else
            "n/a"

    let private mean (values: float[]) : float =
        if values.Length = 0 then nan else Array.average values

    let private pooled (values: ResizeArray<float[]>) : float[] =
        let total = values |> Seq.sumBy Array.length
        let result = Array.zeroCreate<float> total
        let mutable offset = 0
        for repetition in values do
            Array.Copy(repetition, 0, result, offset, repetition.Length)
            offset <- offset + repetition.Length
        result

    let private quantileOf (q: float) (values: ResizeArray<float[]>) : float =
        let all = pooled values
        if all.Length = 0 then nan else BenchStatistics.quantile q all

    /// One measured target inside one scenario cell.
    type private TargetRow =
        { Name: string
          Samples: ResizeArray<float[]>
          Ttfb: ResizeArray<float[]>
          Events: ResizeArray<float[]>
          Gc: BenchMacro.GcAccumulator option
          mutable CpuMs: float
          mutable CpuMeasured: bool
          mutable Requests: int
          mutable Errors: int
          mutable RssIdle: int64 option
          mutable RssFinal: int64 option }

    /// Attribution numbers derived from one cell, ready for JSON and printing.
    type private TargetMeasure =
        { Name: string
          Requests: int
          Errors: int
          MeanUs: float
          P50Us: float
          P90Us: float
          P99Us: float
          P999Us: float
          TtfbP50Us: float
          EventP99Us: float
          EventOverheadP99Us: float
          CpuUsPerRequest: float
          CpuShareP50: float
          AllocBytesPerRequest: float
          GcPerThousandRequests: float
          GcPauseMsPer100k: float
          Gen0: int
          Gen1: int
          Gen2: int
          RssIdleBytes: int64 option
          RssFinalBytes: int64 option }

    type private CellReport =
        { Scenario: string
          Concurrency: int
          RequestBytes: int
          Measures: TargetMeasure list
          Overheads: (string * BenchStatistics.Interval * BenchStatistics.Interval) list
          Ratios: (string * BenchStatistics.Interval * BenchStatistics.Interval) list
          Unavailable: (string * string) list }

    type private FitReport =
        { FixedUs: float
          UsPerKb: float
          R2: float
          Points: int }

    let private newRow (name: string) (gc: BenchMacro.GcAccumulator option) : TargetRow =
        { Name = name
          Samples = ResizeArray<float[]>()
          Ttfb = ResizeArray<float[]>()
          Events = ResizeArray<float[]>()
          Gc = gc
          CpuMs = 0.0
          CpuMeasured = false
          Requests = 0
          Errors = 0
          RssIdle = None
          RssFinal = None }

    let private requestBytes (scenario: BenchEquivalence.Scenario) : int =
        int (FileInfo(scenario.RequestPath).Length)

    let private measureRow (directEvents: ResizeArray<float[]> option) (row: TargetRow) : TargetMeasure =
        let samples = pooled row.Samples
        let cpuUs =
            if row.CpuMeasured && row.Requests > 0 then row.CpuMs * 1000.0 / float row.Requests else nan
        let p50 = if samples.Length = 0 then nan else BenchStatistics.quantile 0.5 samples
        let eventOverheadP99 =
            match directEvents with
            | Some direct when
                row.Name <> "direct"
                && (pooled row.Events).Length > 0
                && (pooled direct).Length > 0
                ->
                let intervals = BenchMacro.overheadPair direct row.Events
                intervals[1].Estimate
            | _ -> nan
        let gcPerThousand, pausePer100k =
            match row.Gc with
            | Some accumulator when accumulator.Measured && accumulator.Requests > 0 ->
                float accumulator.Count * 1000.0 / float accumulator.Requests,
                accumulator.PauseMs * 100000.0 / float accumulator.Requests
            | _ -> nan, nan
        { Name = row.Name
          Requests = row.Requests
          Errors = row.Errors
          MeanUs = mean samples
          P50Us = p50
          P90Us = if samples.Length = 0 then nan else BenchStatistics.quantile 0.9 samples
          P99Us = if samples.Length = 0 then nan else BenchStatistics.quantile 0.99 samples
          P999Us = if samples.Length = 0 then nan else BenchStatistics.quantile 0.999 samples
          TtfbP50Us = quantileOf 0.5 row.Ttfb
          EventP99Us = quantileOf 0.99 row.Events
          EventOverheadP99Us = eventOverheadP99
          CpuUsPerRequest = cpuUs
          CpuShareP50 = if finite cpuUs && finite p50 && p50 > 0.0 then 100.0 * cpuUs / p50 else nan
          AllocBytesPerRequest =
            match row.Gc with
            | Some accumulator when accumulator.Measured && accumulator.Requests > 0 ->
                float accumulator.AllocatedBytes / float accumulator.Requests
            | _ -> nan
          GcPerThousandRequests = gcPerThousand
          GcPauseMsPer100k = pausePer100k
          Gen0 = (match row.Gc with Some accumulator -> accumulator.Gen0 | None -> 0)
          Gen1 = (match row.Gc with Some accumulator -> accumulator.Gen1 | None -> 0)
          Gen2 = (match row.Gc with Some accumulator -> accumulator.Gen2 | None -> 0)
          RssIdleBytes = row.RssIdle
          RssFinalBytes = row.RssFinal }

    /// Least squares over (request bytes, overhead p50). The intercept is the per-request fixed
    /// cost, the slope the payload-scaled cost; a poor fit is reported with its r2, never smoothed.
    let private fitFixedAndPerByte (points: (int * float) list) : FitReport option =
        let usable = points |> List.filter (fun (_, y) -> finite y)
        if usable.Length < 3 then
            None
        else
            let xs = usable |> List.map (fun (bytes, _) -> float bytes) |> Array.ofList
            let ys = usable |> List.map snd |> Array.ofList
            let meanX = Array.average xs
            let meanY = Array.average ys
            let mutable covariance = 0.0
            let mutable variance = 0.0
            for index in 0 .. xs.Length - 1 do
                covariance <- covariance + (xs[index] - meanX) * (ys[index] - meanY)
                variance <- variance + (xs[index] - meanX) * (xs[index] - meanX)
            if variance <= 0.0 then
                None
            else
                let slope = covariance / variance
                let intercept = meanY - slope * meanX
                let mutable residual = 0.0
                let mutable total = 0.0
                for index in 0 .. xs.Length - 1 do
                    let predicted = intercept + slope * xs[index]
                    residual <- residual + (ys[index] - predicted) * (ys[index] - predicted)
                    total <- total + (ys[index] - meanY) * (ys[index] - meanY)
                let r2 = if total > 0.0 then 1.0 - residual / total else nan
                Some
                    { FixedUs = intercept
                      UsPerKb = slope * 1024.0
                      R2 = r2
                      Points = usable.Length }

    let private parseTarget (name: string) : BenchProcesses.Target =
        match name with
        | "direct" -> BenchProcesses.Direct
        | "ghcp" -> BenchProcesses.Ghcp
        | "node" -> BenchProcesses.Node
        | "bun" -> BenchProcesses.Bun
        | other -> failwithf "unknown bench target: %s" other

    let private runCell
        (root: string)
        (artifacts: BenchProcesses.BenchArtifacts)
        (options: ProfileOptions)
        (scenario: BenchEquivalence.Scenario)
        (concurrency: int)
        (queueConcurrency: int)
        (runtimes: Map<string, string>)
        (lines: ResizeArray<string>)
        : CellReport =
        let requestedTargets = options.Targets |> List.map parseTarget
        let tempRoot = Path.Combine(Path.GetTempPath(), "ghcp-profile-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory tempRoot |> ignore
        let mockRunDirectory = Path.Combine(tempRoot, "mock")
        let tlsDirectory = Path.Combine(mockRunDirectory, "tls")
        Directory.CreateDirectory tlsDirectory |> ignore
        let affinityPlan = BenchProcesses.planAffinity options.ProxyCores
        let stampEvents = options.StampEvents || options.InterEventMs > 0
        let children = ResizeArray<Proc.ChildProcess>()
        let proxies = Dictionary<string, BenchMacro.ProxyRuntime>()
        try
            lines.Add(sprintf "PROFILE %s c=%d request %d B" scenario.Id concurrency (requestBytes scenario))
            let frontPort = Proc.findFreePort ()
            let mock =
                BenchProcesses.startMock
                    root
                    artifacts.Mock
                    (Path.Combine(root, "bench", "scenarios"))
                    mockRunDirectory
                    tlsDirectory
                    frontPort
                    false
                    stampEvents
                    options.InterEventMs
            children.Add mock.Child
            let mutable affinityApplied = affinityPlan.Applied
            if affinityApplied
               && not (Proc.setAffinity mock.Child (BenchProcesses.affinityMask affinityPlan.MockCores)) then
                affinityApplied <- false
            let unavailable = ResizeArray<string * string>()
            for target in requestedTargets |> List.distinct do
                if target <> BenchProcesses.Direct then
                    if target <> BenchProcesses.Ghcp && not (BenchBaseline.isInstalled root) then
                        failwith "ghc-proxy baseline is not installed; run `build.fsx bench baseline-setup`"
                    if target = BenchProcesses.Bun && not (Map.containsKey "bun" runtimes) then
                        unavailable.Add("bun", "bun not installed")
                    else
                        let name = BenchProcesses.targetName target
                        let isolation = BenchProcesses.createIsolation (Path.Combine(tempRoot, name)) queueConcurrency
                        let port = Proc.findFreePort ()
                        let child =
                            BenchProcesses.startProxy
                                root
                                artifacts.Ghcp
                                target
                                isolation
                                mock.CaPath
                                frontPort
                                port
                                (target = BenchProcesses.Ghcp)
                                false
                        if affinityApplied
                           && not (Proc.setAffinity child (BenchProcesses.affinityMask affinityPlan.ProxyCores)) then
                            affinityApplied <- false
                        children.Add child
                        proxies[name] <- { Target = target; Child = child; Port = port; Isolation = isolation }
            let activeTargets =
                requestedTargets
                |> List.distinct
                |> List.filter (fun target ->
                    target <> BenchProcesses.Bun
                    || not (unavailable |> Seq.exists (fun (name, _) -> name = "bun")))
            let rows =
                activeTargets
                |> List.map (fun target ->
                    let name = BenchProcesses.targetName target
                    let gc =
                        if target = BenchProcesses.Ghcp then
                            Some(BenchMacro.newGcAccumulator "runtime-stats")
                        else
                            None
                    newRow name gc)
            let rowsByName = rows |> List.map (fun row -> row.Name, row) |> Map.ofList
            let clientMask =
                if affinityApplied then
                    Some(BenchProcesses.affinityMask affinityPlan.ClientCores)
                else
                    None
            let resultDirectory = Path.Combine(tempRoot, "load")
            Directory.CreateDirectory resultDirectory |> ignore
            for row in rows do
                if row.Name <> "direct" then
                    row.RssIdle <- BenchProcesses.processWorkingSet proxies[row.Name].Child
            let runTargetOnce (target: BenchProcesses.Target) (durationSeconds: float) (warmupSeconds: float) : JsonDocument =
                let (url, body) = BenchMacro.loadUrl mock proxies target scenario
                BenchMacro.runLoad
                    root
                    artifacts.Load
                    url
                    (BenchProcesses.targetName target)
                    body
                    concurrency
                    durationSeconds
                    warmupSeconds
                    resultDirectory
                    clientMask
            let rotation = activeTargets |> List.toArray
            for repetition in 0 .. options.Repetitions - 1 do
                let rotated =
                    if rotation.Length = 0 then
                        []
                    else
                        [ for offset in 0 .. rotation.Length - 1 -> rotation[(offset + repetition) % rotation.Length] ]
                for target in rotated do
                    let name = BenchProcesses.targetName target
                    let row = rowsByName[name]
                    if options.WarmupSeconds > 0.0 then
                        (runTargetOnce target 0.0 options.WarmupSeconds).Dispose()
                    let statsBefore =
                        if target = BenchProcesses.Ghcp then BenchProcesses.fetchRuntimeStats proxies[name].Port else None
                    let cpuBefore =
                        match target with
                        | BenchProcesses.Direct -> None
                        | _ -> BenchProcesses.processCpuMs proxies[name].Child
                    let document = runTargetOnce target options.DurationSeconds 0.0
                    let requests =
                        BenchJson.intValue (BenchJson.tryProperty "measured_requests" document.RootElement)
                        |> Option.defaultValue 0
                    let errors =
                        BenchJson.intValue (BenchJson.tryProperty "errors" document.RootElement)
                        |> Option.defaultValue 0
                    let statsAfter =
                        if target = BenchProcesses.Ghcp then BenchProcesses.fetchRuntimeStats proxies[name].Port else None
                    let cpuAfter =
                        match target with
                        | BenchProcesses.Direct -> None
                        | _ -> BenchProcesses.processCpuMs proxies[name].Child
                    (match statsBefore, statsAfter, row.Gc with
                     | Some before, Some after, Some gc -> BenchMacro.addGhcpGc gc before after requests
                     | _ -> ())
                    (match cpuBefore, cpuAfter with
                     | Some before, Some after ->
                         row.CpuMs <- row.CpuMs + max 0.0 (after - before)
                         row.CpuMeasured <- true
                     | _ -> ())
                    row.Requests <- row.Requests + requests
                    row.Errors <- row.Errors + errors
                    row.Samples.Add(BenchMacro.arrayValues "samples_us" document)
                    row.Ttfb.Add(BenchMacro.arrayValues "ttfb_samples_us" document)
                    row.Events.Add(BenchMacro.arrayValues "event_latency_samples_us" document)
                    document.Dispose()
            for row in rows do
                if row.Name <> "direct" then
                    row.RssFinal <- BenchProcesses.processWorkingSet proxies[row.Name].Child
            let directRow = rows |> List.tryFind (fun row -> row.Name = "direct")
            let directEvents = directRow |> Option.map (fun row -> row.Events)
            let measures = rows |> List.map (measureRow directEvents)
            let findMeasure (name: string) = measures |> List.tryFind (fun measure -> measure.Name = name)
            let overheads =
                match directRow with
                | Some direct when direct.Requests > 0 ->
                    measures
                    |> List.filter (fun measure -> measure.Name <> "direct" && measure.Requests > 0)
                    |> List.map (fun measure ->
                        let row = rowsByName[measure.Name]
                        let intervals = BenchMacro.overheadPair direct.Samples row.Samples
                        measure.Name, intervals[0], intervals[1])
                | _ -> []
            let ratios =
                match findMeasure "ghcp" with
                | Some ghcp when ghcp.Requests > 0 ->
                    match directRow with
                    | Some direct ->
                        measures
                        |> List.filter (fun measure ->
                            measure.Name <> "ghcp" && measure.Name <> "direct" && measure.Requests > 0)
                        |> List.map (fun measure ->
                            let row = rowsByName[measure.Name]
                            let intervals =
                                BenchStatistics.ratioIntervals
                                    [| 0.5; 0.99 |]
                                    BenchMacro.Resamples
                                    BenchMacro.Seed
                                    (Array.ofSeq direct.Samples)
                                    (Array.ofSeq rowsByName["ghcp"].Samples)
                                    (Array.ofSeq row.Samples)
                            measure.Name, intervals[0], intervals[1])
                    | None -> []
                | _ -> []
            for measure in measures do
                let allocation =
                    if finite measure.AllocBytesPerRequest then
                        sprintf
                            ", alloc %.0f B/req, gc %.2f/1k req (g0 %d/g1 %d/g2 %d), pause %.1f ms/100k"
                            measure.AllocBytesPerRequest
                            measure.GcPerThousandRequests
                            measure.Gen0
                            measure.Gen1
                            measure.Gen2
                            measure.GcPauseMsPer100k
                    else
                        ""
                let cpu =
                    if finite measure.CpuUsPerRequest then
                        sprintf "cpu %.1f us/req (%.1f%% of p50)" measure.CpuUsPerRequest measure.CpuShareP50
                    else
                        "cpu n/a"
                lines.Add(
                    sprintf
                        "  %-6s %d req, %d err, mean %.1f us, p50 %.1f, p90 %.1f, p99 %.1f, p999 %.1f, ttfb_p50 %.1f, %s%s"
                        measure.Name
                        measure.Requests
                        measure.Errors
                        measure.MeanUs
                        measure.P50Us
                        measure.P90Us
                        measure.P99Us
                        measure.P999Us
                        measure.TtfbP50Us
                        cpu
                        allocation)
                if finite measure.EventP99Us then
                    lines.Add(
                        sprintf
                            "  %-6s event p99 %.1f us raw, event overhead p99 %.1f us"
                            measure.Name
                            measure.EventP99Us
                            measure.EventOverheadP99Us)
            for (name, p50, p99) in overheads do
                match findMeasure name with
                | Some measure ->
                    let directRequests =
                        match directRow with
                        | Some direct -> direct.Requests
                        | None -> 0
                    let minimum = min measure.Requests directRequests
                    let insufficient =
                        if minimum < BenchStatistics.MinimumRequests then
                            sprintf " (insufficient samples: %d requests < %d)" minimum BenchStatistics.MinimumRequests
                        else
                            ""
                    let wait =
                        if finite measure.CpuUsPerRequest && finite p50.Estimate then
                            max 0.0 (p50.Estimate - measure.CpuUsPerRequest)
                        else
                            nan
                    lines.Add(
                        sprintf
                            "  overhead %s vs direct: p50 %s us, p99 %s us; split cpu %.1f us/req, wait %.1f us/req%s"
                            name
                            (formatInterval p50)
                            (formatInterval p99)
                            measure.CpuUsPerRequest
                            wait
                            insufficient)
                | None -> ()
            for (name, p50, p99) in ratios do
                let p50Text =
                    if finite p50.Estimate && finite p50.Lower && finite p50.Upper then
                        sprintf "%.2fx [%.2f, %.2f]" p50.Estimate p50.Lower p50.Upper
                    else
                        "n/a"
                let p99Text = if finite p99.Estimate then sprintf "%.2f" p99.Estimate else "n/a"
                lines.Add(sprintf "  ratio ghcp/%s: p50 %s, p99 %s" name p50Text p99Text)
            for (name, reason) in unavailable do
                lines.Add(sprintf "  %s: n/a (%s)" name reason)
            { Scenario = scenario.Id
              Concurrency = concurrency
              RequestBytes = requestBytes scenario
              Measures = measures
              Overheads = overheads
              Ratios = ratios
              Unavailable = List.ofSeq unavailable }
        finally
            for child in children do
                Proc.stopChild child
            try
                if Directory.Exists tempRoot then
                    Directory.Delete(tempRoot, recursive = true)
            with _ ->
                ()

    let private overheadOf (cell: CellReport) (name: string) : BenchStatistics.Interval option =
        cell.Overheads
        |> List.tryFind (fun (target, _, _) -> target = name)
        |> Option.map (fun (_, p50, _) -> p50)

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

    let private writeJson
        (root: string)
        (options: ProfileOptions)
        (runtimes: Map<string, string>)
        (cells: CellReport list)
        (fits: (int * FitReport) list)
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
                    let minimum = min (requestCount name) (requestCount "direct")
                    if minimum < BenchStatistics.MinimumRequests then
                        writer.WriteBoolean("samples_insufficient", true)
                        writer.WriteString(
                            "samples_reason",
                            sprintf "insufficient samples (%d requests < %d)" minimum BenchStatistics.MinimumRequests)
                    writer.WriteEndObject()
                writer.WriteEndObject()
                writer.WriteStartObject "ratio_p50"
                for (name, p50, p99) in cell.Ratios do
                    writer.WriteStartObject name
                    writeNumberOrNull writer "p50_estimate" p50.Estimate
                    writeNumberOrNull writer "p50_lower" p50.Lower
                    writeNumberOrNull writer "p50_upper" p50.Upper
                    writeNumberOrNull writer "p99_estimate" p99.Estimate
                    let minimum = min (requestCount name) (requestCount "ghcp")
                    if minimum < BenchStatistics.MinimumRequests then
                        writer.WriteBoolean("samples_insufficient", true)
                        writer.WriteString(
                            "samples_reason",
                            sprintf "insufficient samples (%d requests < %d)" minimum BenchStatistics.MinimumRequests)
                    writer.WriteEndObject()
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
            writer.WriteEndObject()
        File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()) + "\n")

    let private summarize
        (cells: CellReport list)
        (fits: (int * FitReport) list)
        (lines: ResizeArray<string>)
        : bool =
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
                        "  %s c=%d: %.1f us/req, %.0f B/req, %.1f%% of p50"
                        cell.Scenario
                        cell.Concurrency
                        measure.CpuUsPerRequest
                        measure.AllocBytesPerRequest
                        measure.CpuShareP50)
        cells
        |> List.forall (fun cell ->
            cell.Measures |> List.forall (fun measure -> measure.Requests > 0 && measure.Errors = 0))

    let private defaultJsonPath (root: string) (dirty: bool) : string =
        let fileName =
            sprintf
                "%s-%s%s-%s-profile.json"
                (DateTime.UtcNow.ToString("yyyy-MM-dd", invariant))
                (Repo.shortSha root)
                (if dirty then "-dirty" else "")
                (Host.machineLabel())
        Path.Combine(root, "artifacts", "bench-profile", fileName)

    let run (root: string) (options: ProfileOptions) : ProfileOutcome =
        if options.Targets.IsEmpty then
            failwith "bench profile needs at least one target (direct, ghcp, node, bun)"
        for target in options.Targets do
            if List.contains target [ "all" ] then
                ()
            elif not (List.contains target [ "direct"; "ghcp"; "node"; "bun" ]) then
                failwithf "unknown bench target: %s" target
        if options.Concurrency.IsEmpty || options.Concurrency |> List.exists (fun value -> value < 1) then
            failwith "bench profile needs --concurrency >= 1"
        if options.DurationSeconds <= 0.0 then
            failwith "bench profile needs --duration > 0"
        if options.WarmupSeconds < 0.0 then
            failwith "bench profile needs --warmup-seconds >= 0"
        if options.Repetitions < 1 then
            failwith "bench profile needs --repetitions >= 1"
        if options.InterEventMs < 0 then
            failwith "bench profile needs --inter-event >= 0"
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
            | Some value when value < maxConcurrency ->
                failwithf "bench profile --queue-concurrency must be >= max concurrency (%d)" maxConcurrency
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
        let passed = summarize (List.ofSeq cells) fits lines
        let path =
            match options.Json with
            | Some value -> Path.GetFullPath(value, root)
            | None -> defaultJsonPath root (Repo.isDirty root)
        writeJson root effectiveOptions runtimes (List.ofSeq cells) fits path
        lines.Add("profile json: " + Path.GetRelativePath(root, path))
        { Passed = passed
          Lines = List.ofSeq lines
          JsonPath = Some path }
