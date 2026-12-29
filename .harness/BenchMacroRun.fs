namespace Ghcp.Harness

module BenchMacroRun =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.Text.Json
    open BenchMacro

    let private runCell
        (root: string)
        (artifacts: BenchProcesses.BenchArtifacts)
        (options: BenchMacroOptions)
        (scenario: BenchEquivalence.Scenario)
        (concurrency: int)
        (queueConcurrency: int)
        (runtimes: Map<string, string>)
        : bool * string list =
        let requestedTargets =
            options.Targets
            |> List.distinct
            |> List.choose (function
                | "direct" -> Some BenchProcesses.Direct
                | "ghcp" -> Some BenchProcesses.Ghcp
                | "node" -> Some BenchProcesses.Node
                | "bun" -> Some BenchProcesses.Bun
                | other -> failwithf "unknown bench target: %s" other)
        let tempRoot = Path.Combine(Path.GetTempPath(), "ghcp-bench-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory tempRoot |> ignore
        let mockRunDirectory = Path.Combine(tempRoot, "mock")
        let sslDirectory = Path.Combine(mockRunDirectory, "tls")
        Directory.CreateDirectory sslDirectory |> ignore
        let proxyCores = options.ProxyCores
        let affinityPlan = BenchProcesses.planAffinity proxyCores
        let stampEvents = options.StampEvents || options.InterEventMs > 0
        let children = ResizeArray<Proc.ChildProcess>()
        let mutable mock: BenchProcesses.MockProcess option = None
        let proxies = System.Collections.Generic.Dictionary<string, ProxyRuntime>()
        let lines = ResizeArray<string>()
        let mutable passed = true
        try
            let frontPort = Proc.findFreePort ()
            let mockProcess =
                BenchProcesses.startMock
                    root
                    artifacts.Mock
                    (Path.Combine(root, "bench", "scenarios"))
                    mockRunDirectory
                    sslDirectory
                    frontPort
                    false
                    stampEvents
                    options.InterEventMs
            mock <- Some mockProcess
            children.Add mockProcess.Child
            let mutable affinityApplied = affinityPlan.Applied
            if affinityPlan.Applied then
                let mockOk = Proc.setAffinity mockProcess.Child (BenchProcesses.affinityMask affinityPlan.MockCores)
                if not mockOk then affinityApplied <- false
            let isolationByTarget = System.Collections.Generic.Dictionary<string, BenchProcesses.Isolation>()
            let startFor (target: BenchProcesses.Target) : Result<ProxyRuntime option, string> =
                match target with
                | BenchProcesses.Direct -> Ok None
                | BenchProcesses.Ghcp ->
                    let runDirectory = Path.Combine(tempRoot, "ghcp")
                    let isolation = BenchProcesses.createIsolation runDirectory queueConcurrency
                    let port = Proc.findFreePort ()
                    let child =
                        BenchProcesses.startProxy root artifacts.Ghcp target isolation mockProcess.CaPath frontPort port options.RuntimeStats options.TraceGc
                    if affinityPlan.Applied then
                        if not (Proc.setAffinity child (BenchProcesses.affinityMask affinityPlan.ProxyCores)) then affinityApplied <- false
                    children.Add child
                    isolationByTarget[BenchProcesses.targetName target] <- isolation
                    Ok(Some { Target = target; Child = child; Port = port; Isolation = isolation })
                | BenchProcesses.Node
                | BenchProcesses.Bun ->
                    if not (BenchBaseline.isInstalled root) then
                        Error "ghc-proxy baseline is not installed; run bench baseline-setup"
                    else
                        let name = BenchProcesses.targetName target
                        let runDirectory = Path.Combine(tempRoot, name)
                        let isolation = BenchProcesses.createIsolation runDirectory queueConcurrency
                        let port = Proc.findFreePort ()
                        let child = BenchProcesses.startProxy root "" target isolation mockProcess.CaPath frontPort port false (target = BenchProcesses.Node && options.TraceGc)
                        if affinityPlan.Applied then
                            if not (Proc.setAffinity child (BenchProcesses.affinityMask affinityPlan.ProxyCores)) then affinityApplied <- false
                        children.Add child
                        isolationByTarget[name] <- isolation
                        Ok(Some { Target = target; Child = child; Port = port; Isolation = isolation })
            let unavailable = ResizeArray<string * string>()
            let mutable fatal: string option = None
            for target in requestedTargets do
                if fatal.IsNone then
                    match startFor target with
                    | Ok(Some runtime) -> proxies[BenchProcesses.targetName target] <- runtime
                    | Ok None -> ()
                    | Error message ->
                        if target = BenchProcesses.Bun then
                            unavailable.Add("bun", message)
                            lines.Add("bun: n/a (" + message + ")")
                        else
                            fatal <- Some message
            match fatal with
            | Some message -> failwith message
            | None ->
                let activeTargets =
                    requestedTargets
                    |> List.filter (fun target ->
                        match target with
                        | BenchProcesses.Bun -> not (unavailable |> Seq.exists (fun (name, _) -> name = "bun"))
                        | _ -> true)
                let targetRuns =
                    activeTargets
                    |> List.map (fun target ->
                        { Name = BenchProcesses.targetName target
                          Documents = ResizeArray<JsonDocument>()
                          Samples = ResizeArray<float[]>()
                          Ttfb = ResizeArray<float[]>()
                          EventsSamples = ResizeArray<float[]>()
                          Gc =
                            match target with
                            | BenchProcesses.Ghcp when options.RuntimeStats -> Some(newGcAccumulator "runtime-stats")
                            | BenchProcesses.Node when options.TraceGc ->
                                let accumulator = newGcAccumulator "trace-gc"
                                accumulator.Unavailable <-
                                    Some "node --trace-gc writes to a pipe-buffered stdout; not measurable without a file redirect"
                                Some accumulator
                            | _ -> None
                          RssIdle = None
                          RssFinal = None
                          RssSteady = None
                          CpuMs = 0.0
                          CpuMeasured = false })
                let runsByName = targetRuns |> List.map (fun run -> run.Name, run) |> Map.ofList
                let clientMask = if affinityPlan.Applied && affinityApplied then Some(BenchProcesses.affinityMask affinityPlan.ClientCores) else None
                let resultDirectory = Path.Combine(tempRoot, "load")
                Directory.CreateDirectory resultDirectory |> ignore
                // Idle RSS after startup, before any request reaches a proxy.
                for run in targetRuns do
                    match run.Name with
                    | "ghcp"
                    | "node"
                    | "bun" ->
                        let runtime = proxies[run.Name]
                        match BenchProcesses.processWorkingSet runtime.Child with
                        | Some value -> run.RssIdle <- Some value
                        | None -> ()
                    | _ -> ()
                let rotation =
                    activeTargets
                    |> List.toArray
                let runTargetOnce (target: BenchProcesses.Target) (durationSeconds: float) (warmupSeconds: float) : JsonDocument =
                    let (url, body) = loadUrl mockProcess proxies target scenario
                    runLoad root artifacts.Load url (BenchProcesses.targetName target) body concurrency durationSeconds warmupSeconds resultDirectory clientMask
                for repetition in 0 .. options.Repetitions - 1 do
                    let rotated =
                        if rotation.Length = 0 then
                            []
                        else
                            [ for offset in 0 .. rotation.Length - 1 -> rotation[(offset + repetition) % rotation.Length] ]
                    for target in rotated do
                        let name = BenchProcesses.targetName target
                        let run = runsByName[name]
                        if options.WarmupSeconds > 0.0 then
                            let warmupDocument = runTargetOnce target 0.0 options.WarmupSeconds
                            warmupDocument.Dispose()
                        let statsBefore =
                            if target = BenchProcesses.Ghcp && options.RuntimeStats then
                                BenchProcesses.fetchRuntimeStats proxies[name].Port
                            else
                                None
                        let cpuBefore =
                            match target with
                            | BenchProcesses.Ghcp
                            | BenchProcesses.Node
                            | BenchProcesses.Bun -> BenchProcesses.processCpuMs proxies[name].Child
                            | BenchProcesses.Direct -> None
                        let document = runTargetOnce target options.DurationSeconds 0.0
                        let requests =
                            match BenchJson.intValue (BenchJson.tryProperty "measured_requests" document.RootElement) with
                            | Some value -> value
                            | None -> 0
                        let errors =
                            match BenchJson.intValue (BenchJson.tryProperty "errors" document.RootElement) with
                            | Some value -> value
                            | None -> 0
                        if requests <= 0 || errors <> 0 then
                            passed <- false
                        let statsAfter =
                            if target = BenchProcesses.Ghcp && options.RuntimeStats then
                                BenchProcesses.fetchRuntimeStats proxies[name].Port
                            else
                                None
                        let cpuAfter =
                            match target with
                            | BenchProcesses.Ghcp
                            | BenchProcesses.Node
                            | BenchProcesses.Bun -> BenchProcesses.processCpuMs proxies[name].Child
                            | BenchProcesses.Direct -> None
                        (match statsBefore, statsAfter, run.Gc with
                         | Some before, Some after, Some gc -> addGhcpGc gc before after requests
                         | _ -> ())
                        (match cpuBefore, cpuAfter with
                         | Some before, Some after ->
                             run.CpuMs <- run.CpuMs + max 0.0 (after - before)
                             run.CpuMeasured <- true
                         | _ -> ())
                        run.Documents.Add document
                        run.Samples.Add(arrayValues "samples_us" document)
                        run.Ttfb.Add(arrayValues "ttfb_samples_us" document)
                        run.EventsSamples.Add(arrayValues "event_latency_samples_us" document)
                // Final RSS and optional steady phase.
                for run in targetRuns do
                    match run.Name with
                    | "ghcp"
                    | "node"
                    | "bun" ->
                        let runtime = proxies[run.Name]
                        match BenchProcesses.processWorkingSet runtime.Child with
                        | Some value -> run.RssFinal <- Some value
                        | None -> ()
                    | _ -> ()
                let steadyInfo =
                    if options.SteadySeconds > 0 then
                        let mutable requests = 0
                        let mutable errors = 0
                        for target in activeTargets do
                            let name = BenchProcesses.targetName target
                            let document = runTargetOnce target (float options.SteadySeconds) 0.0
                            requests <- requests + (BenchJson.intValue (BenchJson.tryProperty "measured_requests" document.RootElement) |> Option.defaultValue 0)
                            errors <- errors + (BenchJson.intValue (BenchJson.tryProperty "errors" document.RootElement) |> Option.defaultValue 0)
                            (match target with
                             | BenchProcesses.Ghcp
                             | BenchProcesses.Node
                             | BenchProcesses.Bun ->
                                 match BenchProcesses.processWorkingSet proxies[name].Child with
                                 | Some value -> runsByName[name].RssSteady <- Some value
                                 | None -> ()
                             | _ -> ())
                            document.Dispose()
                        if errors <> 0 then passed <- false
                        Some(options.SteadySeconds, requests, errors)
                    else
                        None
                let findRun name = runsByName |> Map.tryFind name
                let directRun = findRun "direct"
                let ghcpRun = findRun "ghcp"
                let floorUs =
                    match directRun with
                    | Some run when run.Samples.Count > 0 ->
                        Some(BenchStatistics.resolutionFloor (Array.ofSeq run.Samples))
                    | _ -> None
                let comparisons =
                    match directRun with
                    | None -> []
                    | Some direct ->
                        activeTargets
                        |> List.choose (fun target ->
                            let run = runsByName[BenchProcesses.targetName target]
                            if target = BenchProcesses.Direct then
                                None
                            else
                                let latency =
                                    if run.Samples.Count > 0 then Some(overheadPair direct.Samples run.Samples) else None
                                let ttfb =
                                    match summaryArray direct.Ttfb, summaryArray run.Ttfb with
                                    | Some _, Some _ when run.Ttfb.Count > 0 -> Some(overheadPair direct.Ttfb run.Ttfb)
                                    | _ -> None
                                let eventLatency =
                                    if options.InterEventMs > 0 && run.EventsSamples.Count > 0 && (summaryArray run.EventsSamples).IsSome then
                                        Some(overheadPair direct.EventsSamples run.EventsSamples)
                                    else
                                        None
                                let ratio =
                                    match ghcpRun with
                                    | Some ghcp when target <> BenchProcesses.Ghcp && ghcp.Samples.Count > 0 && run.Samples.Count > 0 ->
                                        let directArrays = Array.ofSeq direct.Samples
                                        let ghcpArrays = Array.ofSeq ghcp.Samples
                                        let otherArrays = Array.ofSeq run.Samples
                                        Some(BenchStatistics.ratioIntervals [| 0.5; 0.99 |] Resamples Seed directArrays ghcpArrays otherArrays)
                                    | _ -> None
                                Some(BenchProcesses.targetName target, latency, ttfb, eventLatency, ratio))
                let gcTop =
                    match ghcpRun with
                    | Some run ->
                        match run.Gc with
                        | Some gc when gc.Measured -> Some(gc.Count, gc.Requests)
                        | _ -> None
                    | None -> None
                let isolation =
                    match isolationByTarget.Values |> Seq.tryHead with
                    | Some value -> value
                    | None -> BenchProcesses.createIsolation (Path.Combine(tempRoot, "isolation")) queueConcurrency
                let resultPath =
                    writeResult
                        root
                        options
                        scenario
                        concurrency
                        queueConcurrency
                        stampEvents
                        affinityPlan
                        affinityApplied
                        isolation
                        runtimes
                        targetRuns
                        (List.ofSeq unavailable)
                        comparisons
                        floorUs
                        gcTop
                        steadyInfo
                lines.Add(sprintf "%s c=%d: %s" scenario.Id concurrency (Path.GetFileName resultPath))
                for run in targetRuns do
                    let latencyP50 =
                        match run.Documents |> Seq.tryHead with
                        | Some document ->
                            BenchJson.tryProperty "latency_us" document.RootElement
                            |> Option.bind (BenchJson.tryProperty "p50")
                            |> Option.bind (fun element -> if element.ValueKind = JsonValueKind.Number then Some(element.GetDouble()) else None)
                        | None -> None
                    let latencyP99 =
                        match run.Documents |> Seq.tryHead with
                        | Some document ->
                            BenchJson.tryProperty "latency_us" document.RootElement
                            |> Option.bind (BenchJson.tryProperty "p99")
                            |> Option.bind (fun element -> if element.ValueKind = JsonValueKind.Number then Some(element.GetDouble()) else None)
                        | None -> None
                    let totalRequests = run.Documents |> Seq.sumBy (fun document -> totalInteger "measured_requests" [ document ])
                    lines.Add(
                        sprintf
                            "  %s: %d requests, p50 %.1f us, p99 %.1f us%s"
                            run.Name
                            totalRequests
                            (defaultArg latencyP50 nan)
                            (defaultArg latencyP99 nan)
                            (if run.Gc |> Option.exists (fun gc -> gc.Measured) then
                                 let gc = run.Gc.Value
                                 sprintf ", gc %d pause %.2f ms" gc.Count gc.PauseMs
                             else
                                 ""))
                for (name, reason) in unavailable do
                    lines.Add(sprintf "  %s: n/a (%s)" name reason)
                for run in targetRuns do
                    for document in run.Documents do
                        document.Dispose()
        finally
            for child in children do
                Proc.stopChild child
            try
                if Directory.Exists tempRoot then
                    Directory.Delete(tempRoot, recursive = true)
            with _ ->
                ()
        passed, List.ofSeq lines

    let run (root: string) (options: BenchMacroOptions) : BenchMacroOutcome =
        if options.Targets.IsEmpty then
            failwith "bench macro needs at least one target (direct, ghcp, node, bun)"
        for target in options.Targets do
            if target <> "direct" && target <> "ghcp" && target <> "node" && target <> "bun" && target <> "all" then
                failwithf "unknown bench target: %s" target
        if options.Concurrency.IsEmpty || options.Concurrency |> List.exists (fun value -> value < 1) then
            failwith "bench macro needs --concurrency >= 1"
        if options.DurationSeconds <= 0.0 then
            failwith "bench macro needs --duration > 0"
        if options.WarmupSeconds < 0.0 then
            failwith "bench macro needs --warmup-seconds >= 0"
        if options.Repetitions < 1 then
            failwith "bench macro needs --repetitions >= 1"
        if options.InterEventMs < 0 then
            failwith "bench macro needs --inter-event >= 0"
        let scenarios = BenchEquivalence.loadScenarios root
        let scenarioIds = scenarios |> List.map (fun scenario -> scenario.Id)
        let requestedScenarios =
            if options.Scenarios = [ "all" ] then scenarioIds
            else options.Scenarios
        for id in requestedScenarios do
            if not (List.contains id scenarioIds) then
                failwithf "unknown scenario: %s" id
        let selectedScenarios = scenarios |> List.filter (fun scenario -> List.contains scenario.Id requestedScenarios)
        let requestedTargets =
            if List.contains "all" options.Targets then [ "direct"; "ghcp"; "node"; "bun" ]
            else options.Targets |> List.distinct
        if List.contains "node" requestedTargets || List.contains "bun" requestedTargets then
            if not (BenchBaseline.isInstalled root) then
                failwith "ghc-proxy baseline is not installed; run `build.fsx bench baseline-setup`"
        let maxConcurrency = options.Concurrency |> List.max
        let queueConcurrency =
            match options.QueueConcurrency with
            | Some value when value < maxConcurrency ->
                failwithf "bench macro --queue-concurrency must be >= max concurrency (%d)" maxConcurrency
            | Some value -> value
            | None -> maxConcurrency
        let artifacts = BenchProcesses.loadArtifacts root options.SkipPublish
        let runtimes = BenchProcesses.runtimeVersions root
        let effectiveOptions = { options with Targets = requestedTargets }
        let lines = ResizeArray<string>()
        let mutable passed = true
        for scenario in selectedScenarios do
            for concurrency in options.Concurrency do
                let cellPassed, cellLines =
                    runCell root artifacts effectiveOptions scenario concurrency queueConcurrency runtimes
                passed <- passed && cellPassed
                for line in cellLines do
                    lines.Add line
        { Passed = passed
          Lines = List.ofSeq lines }

