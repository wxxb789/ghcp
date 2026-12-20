namespace Ghcp.Harness

module BenchMacro =

    open System
    open System.IO
    open System.Text
    open System.Text.Json

    type BenchMacroOptions =
        { Scenario: string
          Targets: string list
          Concurrency: int
          Requests: int
          Warmup: int
          Repetitions: int
          SkipPublish: bool }

    type BenchMacroOutcome =
        { Passed: bool
          Lines: string list }

    let private minimumMeasuredRequests = 10_000

    /// The mock rejects a Copilot chat request without this bearer (MockCredentials.CopilotBearer).
    let private mockBearer = "mock-copilot-token-0001"

    /// The load client writes its result to a file rather than stdout: a 200,000-request window carries
    /// megabytes of raw samples, and `Proc.MaxCaptureBytes` elides the middle of a captured pipe, which
    /// leaves a JSON suffix that parses as nothing.
    let readResultFile (path: string) : JsonDocument =
        if not (File.Exists path) then
            failwithf "load client wrote no result file: %s" path

        JsonDocument.Parse(File.ReadAllText path)

    let private latency (document: JsonDocument) (percentile: string) : double =
        document.RootElement.GetProperty("latency_us").GetProperty(percentile).GetDouble()

    let private measuredRequests (document: JsonDocument) : int =
        document.RootElement.GetProperty("measured_requests").GetInt32()

    let private errors (document: JsonDocument) : int =
        document.RootElement.GetProperty("errors").GetInt32()

    let private writeResult
        (root: string)
        (options: BenchMacroOptions)
        (rid: string)
        (loads: (string * JsonDocument list) list)
        (overheadLoads: (float * float) option)
        : string =
        let directory = Path.Combine(root, "bench", "results")
        Directory.CreateDirectory directory |> ignore

        let dirty = Repo.isDirty root

        let fileName =
            sprintf
                "%s-%s%s-%s.json"
                (DateTime.UtcNow.ToString("yyyy-MM-dd"))
                (Repo.shortSha root)
                (if dirty then "-dirty" else "")
                (Host.machineLabel())

        let path = Path.Combine(directory, fileName)
        use stream = new MemoryStream()

        do
            use writer = new Utf8JsonWriter(stream)
            writer.WriteStartObject()
            writer.WriteNumber("schema_version", 1)
            writer.WriteString("run_kind", "ghcp-only")
            writer.WriteString("stage", "pre-parity")
            writer.WriteStartObject("source")
            writer.WriteString("commit", Repo.headSha root)
            writer.WriteBoolean("dirty", dirty)
            writer.WriteEndObject()
            writer.WriteString("scenario", options.Scenario)
            writer.WriteNumber("concurrency", options.Concurrency)
            writer.WriteNumber("requests", options.Requests)
            writer.WriteNumber("warmup_requests", options.Warmup)
            writer.WriteString("created_at", DateTime.UtcNow.ToString("o"))
            writer.WriteString("runtime_identifier", rid)
            writer.WriteString("machine", Host.machineLabel())
            writer.WriteString("os", Host.osLabel())
            writer.WriteNumber("logical_cores", Host.logicalCores())
            writer.WriteString("dotnet_version", Environment.Version.ToString())
            writer.WriteStartObject("mock")
            writer.WriteNumber("ttfb_ms", 0)
            writer.WriteNumber("inter_event_ms", 0)
            writer.WriteEndObject()
            writer.WriteStartObject("targets")

            // `bench compare` reads `targets.<t>.repetitions` as one sample array per measured window, so every
            // repetition's raw samples travel with the row; the summary fields come from the first window.
            for target, documents in loads do
                writer.WritePropertyName target
                writer.WriteStartObject()

                for property in (List.head documents).RootElement.EnumerateObject() do
                    if property.Name <> "samples_us" then
                        property.WriteTo writer

                writer.WriteStartArray("repetitions")

                for document in documents do
                    document.RootElement.GetProperty("samples_us").WriteTo writer

                writer.WriteEndArray()
                writer.WriteEndObject()

            writer.WriteEndObject()

            match overheadLoads with
            | Some(p50, p99) ->
                writer.WriteStartObject("overhead_us")
                writer.WriteNumber("p50", Math.Round(p50, 3))
                writer.WriteNumber("p99", Math.Round(p99, 3))
                writer.WriteEndObject()
            | None -> ()

            writer.WriteEndObject()

        File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()) + "\n")
        path

    let run (root: string) (options: BenchMacroOptions) : BenchMacroOutcome =
        if options.Scenario <> "S1" then
            failwithf "bench macro supports S1 only in this increment (got %s)" options.Scenario

        if options.Targets.IsEmpty then
            failwith "bench macro needs at least one target (ghcp, direct)"

        for target in options.Targets do
            if target <> "ghcp" && target <> "direct" then
                failwithf "unknown bench target: %s (expected ghcp or direct)" target

        if options.Concurrency < 1 then
            failwith "bench macro needs --concurrency >= 1"

        if options.Repetitions < 1 then
            failwith "bench macro needs --repetitions >= 1"

        let rid = Host.hostRuntimeIdentifier ()

        let artifacts =
            if options.SkipPublish then
                Publish.reusableArtifacts root rid Publish.allProjects
            else
                Publish.publishProjects root rid Publish.allProjects

        let executable project = (artifacts |> List.find (fun artifact -> artifact.Project = project)).Executable

        let mockExecutable = executable "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj"
        let ghcpExecutable = executable "src/Ghcp/Ghcp.csproj"
        let loadExecutable = executable "tools/Ghcp.LoadClient/Ghcp.LoadClient.csproj"
        let requestPath = Path.Combine(root, "bench", "scenarios", "s1", "request.json")
        let children = new System.Collections.Generic.List<Proc.ChildProcess>()
        let resultDirectory = Path.Combine(Path.GetTempPath(), "ghcp-bench-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory resultDirectory |> ignore

        try
            let mockPort = Proc.findFreePort ()

            let mock =
                Proc.startReady
                    root
                    "mock"
                    []
                    (Proc.publishedExecutable root mockExecutable)
                    [ "--port"; string mockPort; "--ttfb"; "0"; "--inter-event"; "0"; "--scenarios"; Path.Combine(root, "bench", "scenarios") ]
                    mockPort

            children.Add mock

            let runLoad (target: string) (url: string) : JsonDocument =
                let resultPath =
                    Path.Combine(resultDirectory, sprintf "%s-%s.json" target (Guid.NewGuid().ToString("N")))

                let arguments =
                    [ "--url"
                      url
                      "--target"
                      target
                      "--body"
                      requestPath
                      "--concurrency"
                      string options.Concurrency
                      "--requests"
                      string options.Requests
                      "--warmup"
                      string options.Warmup
                      "--bearer"
                      mockBearer
                      "--result-file"
                      resultPath ]

                let result = Proc.runCapture root [] (Some(TimeSpan.FromMinutes 20.0)) loadExecutable arguments
                Proc.requireSuccess (sprintf "load client %s" target) result
                let document = readResultFile resultPath
                File.Delete resultPath
                document

            let runLoads (target: string) (url: string) : JsonDocument list =
                [ for _ in 1 .. options.Repetitions -> runLoad target url ]

            let loads = ResizeArray<string * JsonDocument list>()

            if List.contains "direct" options.Targets then
                loads.Add("direct", runLoads "direct" (sprintf "http://127.0.0.1:%d/chat/completions" mockPort))

            if List.contains "ghcp" options.Targets then
                let ghcpPort = Proc.findFreePort ()

                let ghcp =
                    Proc.startReady
                        root
                        "ghcp"
                        []
                        (Proc.publishedExecutable root ghcpExecutable)
                        [ "start"
                          "--port"
                          string ghcpPort
                          "--github-token"
                          "mock-github-token"
                          "--github-api-base-url"
                          sprintf "http://127.0.0.1:%d" mockPort ]
                        ghcpPort

                children.Add ghcp
                loads.Add("ghcp", runLoads "ghcp" (sprintf "http://127.0.0.1:%d/chat/completions" ghcpPort))

            let loads = List.ofSeq loads
            let lines = ResizeArray<string>()
            let mutable passed = true

            for target, documents in loads do
                let measured = documents |> List.sumBy measuredRequests
                let errorCount = documents |> List.sumBy errors

                let targetPassed =
                    documents
                    |> List.forall (fun document ->
                        let repetitionMeasured = measuredRequests document
                        repetitionMeasured >= minimumMeasuredRequests
                        && repetitionMeasured >= options.Requests
                        && errors document = 0)

                passed <- passed && targetPassed

                let sampleCount =
                    documents
                    |> List.sumBy (fun document -> document.RootElement.GetProperty("samples_us").GetArrayLength())

                lines.Add(
                    sprintf
                        "%s: %d repetitions, %d measured (%d samples), %d errors, p50 %.1f us, p99 %.1f us%s"
                        target
                        documents.Length
                        measured
                        sampleCount
                        errorCount
                        (latency (List.head documents) "p50")
                        (latency (List.head documents) "p99")
                        (if targetPassed then "" else "  <-- below threshold")
                )

            let overheadLoads =
                match
                    loads |> List.tryFind (fun (target, _) -> target = "direct"),
                    loads |> List.tryFind (fun (target, _) -> target = "ghcp")
                with
                | Some(_, direct), Some(_, ghcp) ->
                    let directDocument = List.head direct
                    let ghcpDocument = List.head ghcp

                    Some(
                        latency ghcpDocument "p50" - latency directDocument "p50",
                        latency ghcpDocument "p99" - latency directDocument "p99"
                    )
                | _ -> None

            let resultPath = writeResult root options rid loads overheadLoads
            lines.Add("result: " + Path.GetRelativePath(root, resultPath).Replace('\\', '/'))

            match overheadLoads with
            | Some(p50, p99) -> lines.Add(sprintf "overhead: p50 %.1f us, p99 %.1f us" p50 p99)
            | None -> ()

            for _, documents in loads do
                for document in documents do
                    document.Dispose()

            { Passed = passed
              Lines = List.ofSeq lines }
        finally
            for child in children do
                Proc.stopChild child

            if Directory.Exists resultDirectory then
                Directory.Delete(resultDirectory, recursive = true)
