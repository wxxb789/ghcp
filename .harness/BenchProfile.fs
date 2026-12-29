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

    let round3 (value: float) : float = Math.Round(value, 3)

    let finite (value: float) : bool =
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
    type TargetMeasure =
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

    type CellReport =
        { Scenario: string
          Mode: string
          Concurrency: int
          RequestBytes: int
          Measures: TargetMeasure list
          Overheads: (string * BenchStatistics.Interval * BenchStatistics.Interval) list
          Ratios: (string * BenchStatistics.Interval * BenchStatistics.Interval) list
          Unavailable: (string * string) list }

    /// Fixed + per-byte split for CPU or allocations, measured over the cells of one scenario mode.
    type Decomposition =
        { Mode: string
          Concurrency: int
          CpuFixedUs: float
          CpuNsPerByte: float
          AllocFixedBytes: float
          AllocPerByte: float
          R2: float
          Points: int }

    type FitReport =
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

    let private measureRow
        (concurrency: int)
        (directEvents: ResizeArray<float[]> option)
        (row: TargetRow)
        : TargetMeasure =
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
          // At c>1 this ratio mixes per-request CPU with queueing wait, so it is only reported for
          // a single in-flight request; elsewhere it is n/a.
          CpuShareP50 =
            if concurrency = 1 && finite cpuUs && finite p50 && p50 > 0.0 then
                100.0 * cpuUs / p50
            else
                nan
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

    /// Ordinary least squares over (x, y): slope, intercept and r2. Two distinct x values give an
    /// exact line (r2 = 1); fewer than two usable points give None.
    let linearFit (points: (float * float) list) : (float * float * float * int) option =
        let usable = points |> List.filter (fun (x, y) -> finite x && finite y)
        if usable.Length < 2 then
            None
        else
            let xs = usable |> List.map fst |> Array.ofList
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
                let r2 = if total > 0.0 then 1.0 - residual / total else 1.0
                Some(slope, intercept, r2, usable.Length)

    /// Least squares over (request bytes, overhead p50). The intercept is the per-request fixed
    /// cost, the slope the payload-scaled cost; a poor fit is reported with its r2, never smoothed.
    let fitFixedAndPerByte (points: (int * float) list) : FitReport option =
        let usable = points |> List.filter (fun (_, y) -> finite y)
        let bytes = usable |> List.map fst
        let spread = if bytes.IsEmpty then 0 else (List.max bytes) / max 1 (List.min bytes)
        // Cells of the same payload size carry no slope information; a fit needs a real spread.
        if usable.Length < 3 || spread < 2 then
            None
        else
            match linearFit [ for (bytes, overhead) in usable -> float bytes, overhead ] with
            | None -> None
            | Some(slope, intercept, r2, count) ->
                Some
                    { FixedUs = intercept
                      UsPerKb = slope * 1024.0
                      R2 = r2
                      Points = count }

    /// One scenario mode's CPU and allocation split at one concurrency, computed from the measured
    /// cells (never hand arithmetic): cpu = fixed + per-byte, alloc = fixed + per-byte.
    let decompose (cells: CellReport list) (mode: string) (concurrency: int) : Decomposition option =
        let group =
            cells
            |> List.filter (fun cell -> cell.Mode = mode && cell.Concurrency = concurrency)
            |> List.choose (fun cell ->
                cell.Measures
                |> List.tryFind (fun measure -> measure.Name = "ghcp")
                |> Option.map (fun measure -> cell.RequestBytes, measure))
            |> List.filter (fun (_, measure) ->
                finite measure.CpuUsPerRequest
                && measure.CpuUsPerRequest > 0.0
                && measure.Requests > 0)
        let cpuPoints = group |> List.map (fun (bytes, measure) -> float bytes, measure.CpuUsPerRequest)
        let allocPoints =
            group
            |> List.filter (fun (_, measure) -> finite measure.AllocBytesPerRequest)
            |> List.map (fun (bytes, measure) -> float bytes, measure.AllocBytesPerRequest)
        let bytes = group |> List.map fst
        let spread = if bytes.IsEmpty then 0 else (List.max bytes) / max 1 (List.min bytes)
        match linearFit cpuPoints, linearFit allocPoints with
        | Some(slope, intercept, r2, count), Some(allocSlope, allocIntercept, _, _) when
            spread >= 2
            && slope > 0.0
            && intercept >= 0.0
            && allocSlope > 0.0
            && allocIntercept >= 0.0
            ->
            Some
                { Mode = mode
                  Concurrency = concurrency
                  CpuFixedUs = intercept
                  CpuNsPerByte = slope * 1000.0
                  AllocFixedBytes = allocIntercept
                  AllocPerByte = allocSlope
                  R2 = r2
                  Points = count }
        | _ -> None

    /// Profile-option validation, separated from execution so the rejections are testable.
    let validateOptions (options: ProfileOptions) : Result<unit, string> =
        let known name = List.contains name [ "all"; "direct"; "ghcp"; "node"; "bun" ]
        let unknownTarget = options.Targets |> List.tryFind (known >> not)
        match unknownTarget with
        | Some name -> Error(sprintf "unknown bench target: %s" name)
        | None when options.Targets.IsEmpty -> Error "bench profile needs at least one target (direct, ghcp, node, bun)"
        | None when options.Concurrency.IsEmpty || options.Concurrency |> List.exists (fun value -> value < 1) ->
            Error "bench profile needs --concurrency >= 1"
        | None when options.DurationSeconds <= 0.0 -> Error "bench profile needs --duration > 0"
        | None when options.WarmupSeconds < 0.0 -> Error "bench profile needs --warmup-seconds >= 0"
        | None when options.Repetitions < 1 -> Error "bench profile needs --repetitions >= 1"
        | None when options.InterEventMs < 0 -> Error "bench profile needs --inter-event >= 0"
        | None ->
            let maxConcurrency = options.Concurrency |> List.max
            match options.QueueConcurrency with
            | Some value when value < maxConcurrency ->
                Error(sprintf "bench profile --queue-concurrency must be >= max concurrency (%d)" maxConcurrency)
            | _ -> Ok()

    /// A cell passes only when every measured target saw requests and none failed.
    let cellPassed (requests: int) (errors: int) : bool = requests > 0 && errors = 0

    let private parseTarget (name: string) : BenchProcesses.Target =
        match name with
        | "direct" -> BenchProcesses.Direct
        | "ghcp" -> BenchProcesses.Ghcp
        | "node" -> BenchProcesses.Node
        | "bun" -> BenchProcesses.Bun
        | other -> failwithf "unknown bench target: %s" other

    let runCell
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
            let measures = rows |> List.map (measureRow concurrency directEvents)
            let findMeasure (name: string) = measures |> List.tryFind (fun measure -> measure.Name = name)
            // A repetition with no sample would make the bootstrap throw; it is dropped here and the
            // cell is then either labeled insufficient or left without an interval.
            let nonEmpty (values: ResizeArray<float[]>) : ResizeArray<float[]> =
                ResizeArray(values |> Seq.filter (fun samples -> samples.Length > 0))
            let sameRequestCount (left: int) (right: int) : bool =
                min left right >= BenchStatistics.MinimumRequests
            let overheads =
                match directRow with
                | Some direct when direct.Requests > 0 && (nonEmpty direct.Samples).Count > 0 ->
                    measures
                    |> List.filter (fun measure ->
                        measure.Name <> "direct"
                        && measure.Requests > 0
                        && (nonEmpty rowsByName[measure.Name].Samples).Count > 0)
                    |> List.choose (fun measure ->
                        let row = rowsByName[measure.Name]
                        if not (sameRequestCount measure.Requests direct.Requests) then
                            None
                        else
                            let intervals = BenchMacro.overheadPair (nonEmpty direct.Samples) (nonEmpty row.Samples)
                            Some(measure.Name, intervals[0], intervals[1]))
                | _ -> []
            let ratios =
                match findMeasure "ghcp" with
                | Some ghcp when ghcp.Requests > 0 ->
                    match directRow with
                    | Some direct when (nonEmpty direct.Samples).Count > 0 && (nonEmpty rowsByName["ghcp"].Samples).Count > 0 ->
                        measures
                        |> List.filter (fun measure ->
                            measure.Name <> "ghcp"
                            && measure.Name <> "direct"
                            && measure.Requests > 0
                            && sameRequestCount measure.Requests ghcp.Requests
                            && (nonEmpty rowsByName[measure.Name].Samples).Count > 0)
                        |> List.map (fun measure ->
                            let row = rowsByName[measure.Name]
                            let intervals =
                                BenchStatistics.ratioIntervals
                                    [| 0.5; 0.99 |]
                                    BenchMacro.Resamples
                                    BenchMacro.Seed
                                    (Array.ofSeq (nonEmpty direct.Samples))
                                    (Array.ofSeq (nonEmpty rowsByName["ghcp"].Samples))
                                    (Array.ofSeq (nonEmpty row.Samples))
                            measure.Name, intervals[0], intervals[1])
                    | Some _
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
                    if finite measure.CpuUsPerRequest && finite measure.CpuShareP50 then
                        sprintf "cpu %.1f us/req (%.1f%% of p50)" measure.CpuUsPerRequest measure.CpuShareP50
                    elif finite measure.CpuUsPerRequest then
                        sprintf "cpu %.1f us/req" measure.CpuUsPerRequest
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
            for measure in measures do
                if measure.Name <> "direct" then
                    let directRequests =
                        match directRow with
                        | Some direct -> direct.Requests
                        | None -> 0
                    let minimum = min measure.Requests directRequests
                    if minimum < BenchStatistics.MinimumRequests then
                        lines.Add(
                            sprintf
                                "  overhead %s vs direct: n/a (insufficient samples: %d requests < %d)"
                                measure.Name
                                minimum
                                BenchStatistics.MinimumRequests)
            for (name, p50, p99) in overheads do
                match findMeasure name with
                | Some measure ->
                    let wait =
                        if finite measure.CpuUsPerRequest && finite p50.Estimate then
                            max 0.0 (p50.Estimate - measure.CpuUsPerRequest)
                        else
                            nan
                    lines.Add(
                        sprintf
                            "  overhead %s vs direct: p50 %s us, p99 %s us; split cpu %.1f us/req, wait %.1f us/req"
                            name
                            (formatInterval p50)
                            (formatInterval p99)
                            measure.CpuUsPerRequest
                            wait)
                | None -> ()
            match findMeasure "ghcp" with
            | Some ghcp ->
                for measure in measures do
                    if measure.Name <> "ghcp" && measure.Name <> "direct" then
                        let minimum = min measure.Requests ghcp.Requests
                        if minimum < BenchStatistics.MinimumRequests then
                            lines.Add(
                                sprintf
                                    "  ratio ghcp/%s: n/a (insufficient samples: %d requests < %d)"
                                    measure.Name
                                    minimum
                                    BenchStatistics.MinimumRequests)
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
              Mode = scenario.Mode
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

    let overheadOf (cell: CellReport) (name: string) : BenchStatistics.Interval option =
        cell.Overheads
        |> List.tryFind (fun (target, _, _) -> target = name)
        |> Option.map (fun (_, p50, _) -> p50)
