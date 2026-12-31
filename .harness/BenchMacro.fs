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
    let Resamples = 10000

    [<Literal>]
    let Seed = 20260102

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

    let arrayValues (name: string) (document: JsonDocument) : float[] =
        match BenchJson.tryProperty name document.RootElement with
        | Some element when element.ValueKind = JsonValueKind.Array ->
            [| for item in element.EnumerateArray() -> item.GetDouble() |]
        | _ -> [||]

    let totalInteger (name: string) (documents: JsonDocument list) : int =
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

    type GcAccumulator =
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

    let newGcAccumulator (source: string) : GcAccumulator =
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

    let addGhcpGc (accumulator: GcAccumulator) (before: BenchProcesses.RuntimeStatsSnapshot) (after: BenchProcesses.RuntimeStatsSnapshot) (requests: int) : unit =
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

    type TargetRun =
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

    type ProxyRuntime =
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

    let loadUrl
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

    let runLoad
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

    let private writeIntervalBody (writer: Utf8JsonWriter) (interval: BenchStatistics.Interval) : unit =
        if finite interval.Estimate then writer.WriteNumber("estimate", round3 interval.Estimate) else writer.WriteNull "estimate"
        if finite interval.Lower then writer.WriteNumber("lower", round3 interval.Lower) else writer.WriteNull "lower"
        if finite interval.Upper then writer.WriteNumber("upper", round3 interval.Upper) else writer.WriteNull "upper"

    let private writeInterval (writer: Utf8JsonWriter) (name: string) (interval: BenchStatistics.Interval) : unit =
        writer.WriteStartObject name
        writeIntervalBody writer interval
        writer.WriteEndObject()

    /// 95% CIs of p50 and p99 over the per-repetition samples, stratified by repetition, with the writer's
    /// resample count and seed: the interval a summary row carries instead of the raw samples.
    let summaryIntervals (values: ResizeArray<float[]>) : BenchStatistics.Interval[] option =
        if values.Count = 0 || values |> Seq.exists (fun samples -> samples.Length = 0) then
            None
        else
            Some(BenchStatistics.sampleIntervals [| 0.5; 0.99 |] Resamples Seed (Array.ofSeq values))

    /// SHA-256 over every per-repetition sample of all three channels at fixed three decimals, so a committed
    /// summary row can be audited against its raw capture without carrying the samples.
    let sampleDigest
        (latency: ResizeArray<float[]>)
        (ttfb: ResizeArray<float[]>)
        (events: ResizeArray<float[]>)
        : string =
        let builder = StringBuilder()
        builder.Append("samples-v1") |> ignore

        let append (name: string) (values: ResizeArray<float[]>) =
            builder.Append('|').Append(name).Append(':').Append(values.Count) |> ignore

            for samples in values do
                builder.Append('[').Append(samples.Length).Append(':') |> ignore

                for sample in samples do
                    builder.Append((round3 sample).ToString("F3", invariant)).Append(',') |> ignore

                builder.Append(']') |> ignore

        append "latency" latency
        append "ttfb" ttfb
        append "event" events
        SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())) |> Convert.ToHexStringLower

    /// The summary block a schema v3 row carries instead of the raw repetition arrays: per-channel intervals,
    /// per-channel sample counts and one deterministic digest.
    let writeSampleSummary
        (writer: Utf8JsonWriter)
        (latency: ResizeArray<float[]>)
        (ttfb: ResizeArray<float[]>)
        (events: ResizeArray<float[]>)
        : unit =
        let latencyIntervals = summaryIntervals latency
        let ttfbIntervals = summaryIntervals ttfb
        let eventIntervals = summaryIntervals events

        if latencyIntervals.IsSome || ttfbIntervals.IsSome || eventIntervals.IsSome then
            writer.WriteStartObject "intervals"

            for name, intervals in
                [ "latency", latencyIntervals
                  "ttfb", ttfbIntervals
                  "event", eventIntervals ] do
                match intervals with
                | Some values ->
                    writeInterval writer (name + "_p50") values[0]
                    writeInterval writer (name + "_p99") values[1]
                | None -> ()

            writer.WriteEndObject()

        writer.WriteStartObject "samples"
        writer.WriteNumber("latency", latency |> Seq.sumBy Array.length)
        writer.WriteNumber("ttfb", ttfb |> Seq.sumBy Array.length)
        writer.WriteNumber("event", events |> Seq.sumBy Array.length)
        writer.WriteNumber("repetitions", latency.Count)
        writer.WriteString("digest", sampleDigest latency ttfb events)
        writer.WriteEndObject()

    let private pooled (values: ResizeArray<float[]>) : float[] =
        let total = values |> Seq.sumBy Array.length
        let result = Array.zeroCreate<float> total
        let mutable offset = 0
        for repetition in values do
            Array.Copy(repetition, 0, result, offset, repetition.Length)
            offset <- offset + repetition.Length
        result

    let summaryArray (values: ResizeArray<float[]>) : float[] option =
        if values |> Seq.exists (fun array -> array.Length > 0) then Some(pooled values) else None

    let overheadPair (direct: ResizeArray<float[]>) (proxied: ResizeArray<float[]>) : BenchStatistics.Interval[] =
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
                [ "schema=3"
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
        writeSampleSummary writer run.Samples run.Ttfb run.EventsSamples
        writer.WriteEndObject()

    let writeResult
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
            writer.WriteNumber("schema_version", 3)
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
            let runsByName = targetRuns |> List.map (fun run -> run.Name, run) |> Map.ofList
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
                let ttfbRatio =
                    match Map.tryFind "direct" runsByName, Map.tryFind "ghcp" runsByName, Map.tryFind name runsByName with
                    | Some directRun, Some ghcpRun, Some otherRun
                        when directRun.Ttfb.Count > 0
                             && directRun.Ttfb.Count = ghcpRun.Ttfb.Count
                             && ghcpRun.Ttfb.Count = otherRun.Ttfb.Count
                             && Seq.forall (fun (samples: float[]) -> samples.Length > 0) directRun.Ttfb
                             && Seq.forall (fun (samples: float[]) -> samples.Length > 0) ghcpRun.Ttfb
                             && Seq.forall (fun (samples: float[]) -> samples.Length > 0) otherRun.Ttfb ->
                        Some(
                            BenchStatistics.ratioIntervals
                                [| 0.5 |]
                                Resamples
                                Seed
                                (Array.ofSeq directRun.Ttfb)
                                (Array.ofSeq ghcpRun.Ttfb)
                                (Array.ofSeq otherRun.Ttfb)
                        )
                    | _ -> None
                match ttfbRatio with
                | Some values -> writeInterval writer "ttfb_ratio_p50" values[0]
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
