namespace Ghcp.Harness

module BenchMacro =

    open System
    open System.Globalization
    open System.IO
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json

    type BenchMacroOptions =
        { Scenarios: string list
          Targets: string list
          Concurrency: int list
          DurationSeconds: float
          WarmupSeconds: float
          Repetitions: int
          InterEventMs: int
          StampEvents: bool
          RuntimeStats: bool
          TraceGc: bool
          SteadySeconds: int
          ProxyCores: int
          QueueConcurrency: int option
          SkipPublish: bool
          Label: string option }

    type BenchMacroOutcome =
        { Passed: bool
          Lines: string list }

    let private invariant = CultureInfo.InvariantCulture

    [<Literal>]
    let private Resamples = 10000

    [<Literal>]
    let private Seed = 20260102

    /// The mock rejects a Copilot chat request without this bearer (MockCredentials.CopilotBearer).
    let private mockBearer = "mock-copilot-token-0001"

    let private round3 (value: float) : float = Math.Round(value, 3)

    let private finite (value: float) : bool =
        not (Double.IsNaN value) && not (Double.IsInfinity value)

    let private formatSeconds (value: float) : string = value.ToString("0.###", invariant)

    /// The load client writes its result to a file rather than stdout: a 200,000-request window carries
    /// megabytes of raw samples, and `Proc.MaxCaptureBytes` elides the middle of a captured pipe, which
    /// leaves a JSON suffix that parses as nothing.
    let readResultFile (path: string) : JsonDocument =
        if not (File.Exists path) then
            failwithf "load client wrote no result file: %s" path

        JsonDocument.Parse(File.ReadAllText path)

    let private arrayValues (name: string) (document: JsonDocument) : float[] =
        match BenchJson.tryProperty name document.RootElement with
        | Some element when element.ValueKind = JsonValueKind.Array ->
            [| for item in element.EnumerateArray() -> item.GetDouble() |]
        | _ -> [||]

    let private totalInteger (name: string) (documents: JsonDocument list) : int =
        documents
        |> List.sumBy (fun document ->
            match BenchJson.tryProperty name document.RootElement with
            | Some element when element.ValueKind = JsonValueKind.Number -> element.GetInt32()
            | _ -> 0)

    let private totalNumber (name: string) (documents: JsonDocument list) : float =
        documents
        |> List.sumBy (fun document ->
            match BenchJson.tryProperty name document.RootElement with
            | Some element when element.ValueKind = JsonValueKind.Number -> element.GetDouble()
            | _ -> 0.0)

    type private GcAccumulator =
        { mutable Count: int
          mutable PauseMs: float
          mutable AllocatedBytes: int64
          mutable Gen0: int
          mutable Gen1: int
          mutable Gen2: int
          mutable Requests: int
          mutable Measured: bool
          mutable Unavailable: string option
          Source: string }

    let private newGcAccumulator (source: string) : GcAccumulator =
        { Count = 0
          PauseMs = 0.0
          AllocatedBytes = 0L
          Gen0 = 0
          Gen1 = 0
          Gen2 = 0
          Requests = 0
          Measured = false
          Unavailable = None
          Source = source }

    let private addGhcpGc (accumulator: GcAccumulator) (before: BenchProcesses.RuntimeStatsSnapshot) (after: BenchProcesses.RuntimeStatsSnapshot) (requests: int) : unit =
        let gen0 = max 0 (after.Gen0 - before.Gen0)
        let gen1 = max 0 (after.Gen1 - before.Gen1)
        let gen2 = max 0 (after.Gen2 - before.Gen2)
        accumulator.Gen0 <- accumulator.Gen0 + gen0
        accumulator.Gen1 <- accumulator.Gen1 + gen1
        accumulator.Gen2 <- accumulator.Gen2 + gen2
        accumulator.Count <- accumulator.Count + gen0 + gen1 + gen2
        accumulator.PauseMs <- accumulator.PauseMs + max 0.0 (after.GcPauseMs - before.GcPauseMs)
        accumulator.AllocatedBytes <- accumulator.AllocatedBytes + max 0L (after.AllocatedBytes - before.AllocatedBytes)
        accumulator.Requests <- accumulator.Requests + requests
        accumulator.Measured <- true

    type private TargetRun =
        { Name: string
          Documents: ResizeArray<JsonDocument>
          Samples: ResizeArray<float[]>
          Ttfb: ResizeArray<float[]>
          EventsSamples: ResizeArray<float[]>
          Gc: GcAccumulator option
          mutable RssIdle: int64 option
          mutable RssFinal: int64 option
          mutable RssSteady: int64 option
          mutable CpuMs: float
          mutable CpuMeasured: bool }

    type private ProxyRuntime =
        { Target: BenchProcesses.Target
          Child: Proc.ChildProcess
          Port: int
          Isolation: BenchProcesses.Isolation }

    let private directBodyPath (scenario: BenchEquivalence.Scenario) : string =
        let directory = Repo.parentDirectory scenario.RequestPath
        let upstreamName =
            match scenario.UpstreamWire with
            | "copilot-chat" -> "upstream.chat.json"
            | "copilot-messages" -> "upstream.messages.json"
            | "copilot-responses" -> "upstream.responses.json"
            | _ -> ""
        let candidate = Path.Combine(directory, upstreamName)
        if upstreamName <> "" && File.Exists candidate then candidate else scenario.RequestPath

    let private loadUrl
        (mock: BenchProcesses.MockProcess)
        (proxies: System.Collections.Generic.IDictionary<string, ProxyRuntime>)
        (target: BenchProcesses.Target)
        (scenario: BenchEquivalence.Scenario)
        : string * string =
        match target with
        | BenchProcesses.Direct ->
            mock.Url + scenario.UpstreamPath, directBodyPath scenario
        | _ ->
            let proxy = proxies[BenchProcesses.targetName target]
            sprintf "http://127.0.0.1:%d%s" proxy.Port scenario.ClientPath, scenario.RequestPath

    let private runLoad
        (root: string)
        (loadExecutable: string)
        (url: string)
        (targetName: string)
        (bodyPath: string)
        (concurrency: int)
        (durationSeconds: float)
        (warmupSeconds: float)
        (resultDirectory: string)
        (clientMask: nativeint option)
        : JsonDocument =
        let resultPath =
            Path.Combine(resultDirectory, sprintf "%s-%s.json" targetName (Guid.NewGuid().ToString("N")))

        let arguments =
            [ "--url"; url
              "--target"; targetName
              "--body"; bodyPath
              "--concurrency"; string concurrency
              "--requests"; (if durationSeconds > 0.0 then "10000" else "1")
              "--warmup"; "0"
              "--duration"; formatSeconds durationSeconds
              "--warmup-seconds"; formatSeconds warmupSeconds
              "--bearer"; mockBearer
              "--result-file"; resultPath ]

        let timeout = TimeSpan.FromSeconds(durationSeconds + warmupSeconds + 120.0)
        let result =
            match clientMask with
            | Some mask -> Proc.runCaptureWithAffinity root [] (Some timeout) loadExecutable arguments mask
            | None -> Proc.runCapture root [] (Some timeout) loadExecutable arguments
        Proc.requireSuccess (sprintf "load client %s" targetName) result
        let document = readResultFile resultPath
        File.Delete resultPath
        document

    let private writeNumberOrNull (writer: Utf8JsonWriter) (name: string) (value: float) : unit =
        if finite value then writer.WriteNumber(name, round3 value) else writer.WriteNull name

    let private writeInterval (writer: Utf8JsonWriter) (name: string) (interval: BenchStatistics.Interval) : unit =
        writer.WriteStartObject name
        if finite interval.Estimate then writer.WriteNumber("estimate", round3 interval.Estimate) else writer.WriteNull "estimate"
        if finite interval.Lower then writer.WriteNumber("lower", round3 interval.Lower) else writer.WriteNull "lower"
        if finite interval.Upper then writer.WriteNumber("upper", round3 interval.Upper) else writer.WriteNull "upper"
        writer.WriteEndObject()

    let private writeFloatArrays (writer: Utf8JsonWriter) (name: string) (values: ResizeArray<float[]>) : unit =
        writer.WriteStartArray name
        for repetition in values do
            writer.WriteStartArray()
            for value in repetition do
                writer.WriteNumberValue(round3 value)
            writer.WriteEndArray()
        writer.WriteEndArray()

    let private pooled (values: ResizeArray<float[]>) : float[] =
        let total = values |> Seq.sumBy Array.length
        let result = Array.zeroCreate<float> total
        let mutable offset = 0
        for repetition in values do
            Array.Copy(repetition, 0, result, offset, repetition.Length)
            offset <- offset + repetition.Length
        result

    let private summaryArray (values: ResizeArray<float[]>) : float[] option =
        if values |> Seq.exists (fun array -> array.Length > 0) then Some(pooled values) else None

    let private overheadPair (direct: ResizeArray<float[]>) (proxied: ResizeArray<float[]>) : BenchStatistics.Interval[] =
        let directArrays = Array.ofSeq direct
        let proxiedArrays = Array.ofSeq proxied
        if directArrays.Length = 0 || proxiedArrays.Length = 0 then
            [| { Estimate = nan; Lower = nan; Upper = nan }; { Estimate = nan; Lower = nan; Upper = nan } |]
        else
            BenchStatistics.overheadIntervals [| 0.5; 0.99 |] Resamples Seed directArrays proxiedArrays

    let private fingerprint
        (root: string)
        (options: BenchMacroOptions)
        (scenario: BenchEquivalence.Scenario)
        (concurrency: int)
        (queueConcurrency: int)
        (stampEvents: bool)
        (runtimes: Map<string, string>)
        : string =
        let requestHash =
            SHA256.HashData(File.ReadAllBytes scenario.RequestPath) |> Convert.ToHexStringLower
        let text =
            String.Join(
                "\n",
                [ "schema=2"
                  "kind=macro"
                  "scenario=" + scenario.Id
                  "concurrency=" + string concurrency
                  "queue=" + string queueConcurrency
                  "duration=" + formatSeconds options.DurationSeconds
                  "warmup=" + formatSeconds options.WarmupSeconds
                  "repetitions=" + string options.Repetitions
                  "inter_event=" + string options.InterEventMs
                  "stamp=" + string stampEvents
                  "runtime_stats=" + string options.RuntimeStats
                  "trace_gc=" + string options.TraceGc
                  "steady=" + string options.SteadySeconds
                  "proxy_cores=" + string options.ProxyCores
                  "source_commit=" + Repo.headSha root
                  "dirty=" + string (Repo.isDirty root)
                  "request_sha256=" + requestHash
                  "runtimes=" + String.Join(",", runtimes |> Map.toSeq |> Seq.map (fun (name, version) -> name + "=" + version)) ])
        SHA256.HashData(Encoding.UTF8.GetBytes text) |> Convert.ToHexStringLower

    let private writeTarget (writer: Utf8JsonWriter) (run: TargetRun) : unit =
        writer.WriteStartObject run.Name
        let first = run.Documents |> Seq.tryHead
        match first with
        | Some document ->
            for property in document.RootElement.EnumerateObject() do
                if property.Name <> "samples_us"
                   && property.Name <> "ttfb_samples_us"
                   && property.Name <> "event_latency_samples_us"
                   && property.Name <> "errors"
                   && property.Name <> "events"
                   && property.Name <> "requests_per_second" then
                    property.WriteTo writer
        | None -> ()
        let totalRequests = run.Documents |> Seq.sumBy (fun document -> totalInteger "measured_requests" [ document ])
        let totalElapsedMs = run.Documents |> Seq.sumBy (fun document -> totalNumber "elapsed_ms" [ document ])
        let errors = run.Documents |> Seq.sumBy (fun document -> totalInteger "errors" [ document ])
        let events = run.Documents |> Seq.sumBy (fun document -> totalInteger "events" [ document ])
        writer.WriteNumber("total_measured_requests", totalRequests)
        writer.WriteNumber("errors", errors)
        writer.WriteNumber("events", events)
        writer.WriteNumber("total_elapsed_ms", round3 totalElapsedMs)
        writer.WriteNumber(
            "requests_per_second",
            if totalElapsedMs > 0.0 then round3 (float totalRequests * 1000.0 / totalElapsedMs) else 0.0)
        writer.WriteStartObject "cpu"
        if run.CpuMeasured then
            writer.WriteNumber("cpu_ms", round3 run.CpuMs)
            writer.WriteNumber("cpu_seconds", round3 (run.CpuMs / 1000.0))
            writer.WriteNumber(
                "requests_per_cpu_second",
                if run.CpuMs > 0.0 then round3 (float totalRequests / (run.CpuMs / 1000.0)) else 0.0)
        else
            writer.WriteNull "cpu_ms"
            writer.WriteNull "cpu_seconds"
            writer.WriteNull "requests_per_cpu_second"
        writer.WriteEndObject()
        writer.WriteStartObject "rss"
        match run.RssIdle with
        | Some value -> writer.WriteNumber("idle_bytes", value)
        | None -> writer.WriteNull "idle_bytes"
        match run.RssFinal with
        | Some value -> writer.WriteNumber("final_bytes", value)
        | None -> writer.WriteNull "final_bytes"
        match run.RssSteady with
        | Some value -> writer.WriteNumber("steady_bytes", value)
        | None -> writer.WriteNull "steady_bytes"
        writer.WriteEndObject()
        match run.Gc with
        | Some gc when gc.Measured ->
            writer.WriteStartObject "gc"
            writer.WriteNumber("count", gc.Count)
            writer.WriteNumber("requests", gc.Requests)
            writer.WriteNumber("pause_ms", round3 gc.PauseMs)
            writer.WriteNumber("pause_ms_per_100k_requests", round3 (if gc.Requests > 0 then gc.PauseMs * 100000.0 / float gc.Requests else 0.0))
            if gc.Source = "runtime-stats" then
                writer.WriteNumber("gen0", gc.Gen0)
                writer.WriteNumber("gen1", gc.Gen1)
                writer.WriteNumber("gen2", gc.Gen2)
                writer.WriteNumber("allocated_bytes", gc.AllocatedBytes)
                if gc.Requests > 0 then
                    writer.WriteNumber("allocated_bytes_per_request", round3 (float gc.AllocatedBytes / float gc.Requests))
                else
                    writer.WriteNull "allocated_bytes_per_request"
            writer.WriteString("source", gc.Source)
            writer.WriteEndObject()
        | Some gc when gc.Unavailable.IsSome ->
            writer.WriteStartObject "gc"
            writer.WriteString("status", "n/a")
            writer.WriteString("reason", gc.Unavailable.Value)
            writer.WriteString("source", gc.Source)
            writer.WriteEndObject()
        | _ -> ()
        writer.WriteStartArray "repetitions"
        for samples in run.Samples do
            writer.WriteStartArray()
            for sample in samples do
                writer.WriteNumberValue(round3 sample)
            writer.WriteEndArray()
        writer.WriteEndArray()
        writer.WriteStartArray "ttfb_repetitions"
        for samples in run.Ttfb do
            writer.WriteStartArray()
            for sample in samples do
                writer.WriteNumberValue(round3 sample)
            writer.WriteEndArray()
        writer.WriteEndArray()
        writer.WriteStartArray "event_repetitions"
        for samples in run.EventsSamples do
            writer.WriteStartArray()
            for sample in samples do
                writer.WriteNumberValue(round3 sample)
            writer.WriteEndArray()
        writer.WriteEndArray()
        writer.WriteEndObject()

    let private writeResult
        (root: string)
        (options: BenchMacroOptions)
        (scenario: BenchEquivalence.Scenario)
        (concurrency: int)
        (queueConcurrency: int)
        (stampEvents: bool)
        (affinityPlan: BenchProcesses.AffinityPlan)
        (affinityApplied: bool)
        (isolation: BenchProcesses.Isolation)
        (runtimes: Map<string, string>)
        (targetRuns: TargetRun list)
        (unavailable: (string * string) list)
        (comparisons: (string * BenchStatistics.Interval[] option * BenchStatistics.Interval[] option * BenchStatistics.Interval[] option * BenchStatistics.Interval[] option) list)
        (floorUs: float option)
        (gcTop: (int * int) option)
        (steady: (int * int * int) option)
        : string =
        let directory = Path.Combine(root, "bench", "results")
        Directory.CreateDirectory directory |> ignore
        let dirty = Repo.isDirty root
        let fileName =
            sprintf
                "%s-%s%s-%s-%s-c%d%s.json"
                (DateTime.UtcNow.ToString("yyyy-MM-dd", invariant))
                (Repo.shortSha root)
                (if dirty then "-dirty" else "")
                (Host.machineLabel())
                scenario.Id
                concurrency (BenchJson.resultVariant stampEvents options.InterEventMs options.SteadySeconds options.RuntimeStats options.TraceGc)
        let path = Path.Combine(directory, fileName)
        use stream = new MemoryStream()
        do
            let mutable writerOptions = JsonWriterOptions()
            writerOptions.Indented <- true
            use writer = new Utf8JsonWriter(stream, writerOptions)
            writer.WriteStartObject()
            writer.WriteNumber("schema_version", 2)
            writer.WriteString("kind", "macro")
            writer.WriteString("fingerprint", fingerprint root options scenario concurrency queueConcurrency stampEvents runtimes)
            writer.WriteStartObject "source"
            writer.WriteString("commit", Repo.headSha root)
            writer.WriteBoolean("dirty", dirty)
            writer.WriteEndObject()
            writer.WriteString("scenario", scenario.Id)
            writer.WriteString("mode", scenario.Mode)
            writer.WriteNumber("concurrency", concurrency)
            writer.WriteNumber("duration_seconds", round3 options.DurationSeconds)
            writer.WriteNumber("warmup_seconds", round3 options.WarmupSeconds)
            writer.WriteNumber("repetitions", options.Repetitions)
            writer.WriteNumber("inter_event_ms", options.InterEventMs)
            writer.WriteBoolean("stamp_events", stampEvents)
            writer.WriteString("runtime_identifier", Host.hostRuntimeIdentifier ())
            writer.WriteString("machine", Host.machineLabel())
            writer.WriteString("os", Host.osLabel())
            writer.WriteNumber("logical_cores", Host.logicalCores())
            writer.WriteString("dotnet_version", Environment.Version.ToString())
            match options.Label with
            | Some value -> writer.WriteString("label", value)
            | None -> ()
            writer.WriteStartObject "runtimes"
            for pair in runtimes |> Map.toSeq |> Seq.sortBy fst do
                writer.WriteString(pair |> fst, pair |> snd)
            writer.WriteEndObject()
            writer.WriteStartObject "mock"
            writer.WriteNumber("ttfb_ms", 0)
            writer.WriteNumber("inter_event_ms", options.InterEventMs)
            writer.WriteBoolean("stamp_events", stampEvents)
            writer.WriteEndObject()
            writer.WriteStartObject "settings"
            writer.WriteStartArray "targets"
            for target in options.Targets do
                writer.WriteStringValue target
            writer.WriteEndArray()
            writer.WriteNumber("upstream_queue_concurrency", queueConcurrency)
            writer.WriteBoolean("runtime_stats", options.RuntimeStats)
            writer.WriteBoolean("trace_gc", options.TraceGc)
            writer.WriteStartObject "affinity"
            writer.WriteBoolean("applied", affinityApplied)
            writer.WriteString("platform", if OperatingSystem.IsWindows() then "windows" elif OperatingSystem.IsLinux() then "linux" elif OperatingSystem.IsMacOS() then "osx" else "other")
            writer.WriteString("reason", if affinityPlan.Applied && affinityApplied then "disjoint processor masks" else affinityPlan.Reason)
            writer.WriteStartArray "proxy_cores"
            for core in affinityPlan.ProxyCores do
                writer.WriteNumberValue core
            writer.WriteEndArray()
            writer.WriteStartArray "mock_cores"
            for core in affinityPlan.MockCores do
                writer.WriteNumberValue core
            writer.WriteEndArray()
            writer.WriteStartArray "client_cores"
            for core in affinityPlan.ClientCores do
                writer.WriteNumberValue core
            writer.WriteEndArray()
            writer.WriteEndObject()
            writer.WriteEndObject()
            writer.WriteStartObject "isolation"
            writer.WriteStartArray "redirected_variables"
            for variable in isolation.RedirectedVariables do
                writer.WriteStringValue variable
            writer.WriteEndArray()
            writer.WriteStartArray "absolute_candidates"
            for (candidate, exists) in isolation.AbsoluteCandidates do
                writer.WriteStartObject()
                writer.WriteString("path", candidate)
                writer.WriteBoolean("exists", exists)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteNumber("path_removed_directories", isolation.PathRemovedDirectories)
            writer.WriteBoolean("headline", isolation.AbsoluteCandidates |> List.forall (fun (_, exists) -> not exists))
            writer.WriteEndObject()
            if steady.IsSome then
                let (seconds, requests, errors) = steady.Value
                writer.WriteStartObject "steady"
                writer.WriteNumber("seconds", seconds)
                writer.WriteNumber("requests", requests)
                writer.WriteNumber("errors", errors)
                writer.WriteEndObject()
            match floorUs with
            | Some value -> writer.WriteNumber("floor_us", round3 value)
            | None -> writer.WriteNull "floor_us"
            let floorValue = floorUs |> Option.defaultValue nan
            let ghcpP50Upper =
                comparisons
                |> List.tryFind (fun (name, _, _, _, _) -> name = "ghcp")
                |> Option.bind (fun (_, latency, _, _, _) -> latency)
                |> Option.map (fun intervals -> intervals[0].Upper)
            let requestsFor (name: string) : int =
                targetRuns
                |> List.tryFind (fun run -> run.Name = name)
                |> Option.map (fun run -> run.Documents |> Seq.sumBy (fun document -> totalInteger "measured_requests" [ document ]))
                |> Option.defaultValue 0
            let directRequests = requestsFor "direct"
            writer.WriteStartObject "comparisons"
            for (name, latency, ttfb, eventLatency, otherLatency) in comparisons do
                writer.WriteStartObject name
                let targetRequests = requestsFor name
                let minimumRequests = min targetRequests directRequests
                if minimumRequests < BenchStatistics.MinimumRequests then
                    writer.WriteBoolean("samples_insufficient", true)
                    writer.WriteString(
                        "samples_reason",
                        sprintf "insufficient samples (%d requests < %d)" minimumRequests BenchStatistics.MinimumRequests)
                match latency with
                | Some intervals ->
                    writeInterval writer "p50" intervals[0]
                    writeInterval writer "p99" intervals[1]
                | None -> ()
                match ttfb with
                | Some intervals ->
                    writeInterval writer "ttfb_p50" intervals[0]
                    writeInterval writer "ttfb_p99" intervals[1]
                | None -> ()
                match eventLatency with
                | Some intervals ->
                    writeInterval writer "event_p50" intervals[0]
                    writeInterval writer "event_p99" intervals[1]
                    if minimumRequests < BenchStatistics.MinimumRequests then
                        writer.WriteString("event_p99_status", "n/a")
                        writer.WriteString(
                            "event_p99_reason",
                            sprintf "insufficient samples (%d requests < %d)" minimumRequests BenchStatistics.MinimumRequests)
                    elif not (finite intervals[1].Lower) || intervals[1].Lower < 0.0 then
                        writer.WriteString("event_p99_status", "n/a")
                        writer.WriteString("event_p99_reason", "unstable interval (event p99 lower CI < 0)")
                | None -> ()
                match otherLatency with
                | Some intervals ->
                    writeInterval writer "ratio_p50" intervals[0]
                    writeInterval writer "ratio_p99" intervals[1]
                    if name <> "ghcp" then
                        let floorLimited =
                            match ghcpP50Upper with
                            | Some upper -> BenchStatistics.floorLimited upper floorValue
                            | None -> false
                        let floorRatio =
                            match latency with
                            | Some latencyIntervals -> BenchStatistics.floorLimitedRatio latencyIntervals[0].Estimate floorValue
                            | None -> nan
                        writer.WriteBoolean("floor_limited_p50", floorLimited)
                        if floorLimited && finite floorRatio then
                            writer.WriteNumber("floor_limited_ratio_p50", round3 floorRatio)
                        else
                            writer.WriteNull "floor_limited_ratio_p50"
                        let lowerBound = if floorLimited then floorRatio else intervals[0].Lower
                        writer.WriteBoolean("target_met", BenchStatistics.meetsTarget lowerBound)
                | None -> ()
                writer.WriteEndObject()
            writer.WriteEndObject()
            writer.WriteStartObject "targets"
            for run in targetRuns do
                writeTarget writer run
            for (name, reason) in unavailable do
                writer.WriteStartObject name
                writer.WriteString("status", "n/a")
                writer.WriteString("reason", reason)
                writer.WriteEndObject()
            writer.WriteEndObject()
            match comparisons |> List.tryFind (fun (name, _, _, _, _) -> name = "ghcp") with
            | Some(_, Some intervals, _, _, _) ->
                writer.WriteStartObject "overhead_us"
                writer.WriteNumber("p50", round3 intervals[0].Estimate)
                writer.WriteNumber("p99", round3 intervals[1].Estimate)
                writer.WriteEndObject()
                writer.WriteStartObject "baseline_overhead_us"
                writer.WriteNumber("p50", round3 intervals[0].Estimate)
                writer.WriteNumber("p99", round3 intervals[1].Estimate)
                writer.WriteEndObject()
            | _ -> ()
            match gcTop with
            | Some(count, requests) ->
                writer.WriteStartObject "gc"
                writer.WriteNumber("count", count)
                writer.WriteNumber("requests", requests)
                writer.WriteEndObject()
            | None -> writer.WriteNull "gc"
            writer.WriteEndObject()
        File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()) + "\n")
        path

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
