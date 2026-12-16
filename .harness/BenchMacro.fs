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
          SkipPublish: bool }

    type BenchMacroOutcome =
        { ResultPath: string
          Passed: bool
          Lines: string list }

    let private minimumMeasuredRequests = 10_000

    /// The mock rejects a Copilot chat request without this bearer (MockExpectations.CopilotBearer).
    let private mockBearer = "mock-copilot-token-0001"

    let private readLoadResult (stdout: string) : JsonDocument =
        match Output.nonEmptyLines stdout |> Array.tryLast with
        | Some line -> JsonDocument.Parse(line)
        | None -> failwith "load client produced no JSON result"

    let private latency (document: JsonDocument) (percentile: string) : double =
        document.RootElement.GetProperty("latency_us").GetProperty(percentile).GetDouble()

    let private measuredRequests (document: JsonDocument) : int =
        document.RootElement.GetProperty("measured_requests").GetInt32()

    let private errors (document: JsonDocument) : int =
        document.RootElement.GetProperty("errors").GetInt32()

    let private artifactPath (root: string) (rid: string) (project: string) : string =
        let name =
            match Path.GetFileNameWithoutExtension project with
            | "Ghcp" -> "ghcp"
            | "Ghcp.MockUpstream" -> "ghcp-mock"
            | "Ghcp.LoadClient" -> "ghcp-load"
            | other -> other

        let path = Path.Combine(Publish.outputDirectory root rid, name + Host.executableSuffix())

        if not (File.Exists path) then
            failwithf "missing published binary %s; run build.fsx publish first" path

        path

    let private startReady (root: string) (name: string) (executable: string) (arguments: string list) (port: int) : Proc.ChildProcess =
        let child = Proc.startBackgroundLogged root name [] executable arguments

        if not (Proc.waitForTcp "127.0.0.1" port (TimeSpan.FromSeconds 30.0)) then
            Proc.stopChild child
            failwithf "process did not become ready: %s on port %d (log %s)" executable port child.LogPath

        child

    let private writeResult
        (root: string)
        (options: BenchMacroOptions)
        (rid: string)
        (loads: (string * JsonDocument) list)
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
            writer.WriteString("label", "pre-parity")
            writer.WriteString("comparison", "ghcp-only")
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
            writer.WriteStartObject("mock")
            writer.WriteNumber("ttfb_ms", 0)
            writer.WriteNumber("inter_event_ms", 0)
            writer.WriteEndObject()
            writer.WriteStartObject("targets")

            for target, document in loads do
                writer.WritePropertyName target
                document.RootElement.WriteTo(writer)

            writer.WriteEndObject()

            match
                loads |> List.tryFind (fun (target, _) -> target = "direct"),
                loads |> List.tryFind (fun (target, _) -> target = "ghcp")
            with
            | Some(_, direct), Some(_, ghcp) ->
                writer.WriteStartObject("overhead_us")
                writer.WriteNumber("p50", Math.Round(latency ghcp "p50" - latency direct "p50", 3))
                writer.WriteNumber("p99", Math.Round(latency ghcp "p99" - latency direct "p99", 3))
                writer.WriteEndObject()
            | _ -> ()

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

        let rid = Host.hostRuntimeIdentifier ()

        if not options.SkipPublish then
            Publish.publishProjects root rid Publish.allProjects |> ignore

        let mockExecutable = artifactPath root rid "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj"
        let ghcpExecutable = artifactPath root rid "src/Ghcp/Ghcp.csproj"
        let loadExecutable = artifactPath root rid "tools/Ghcp.LoadClient/Ghcp.LoadClient.csproj"
        let requestPath = Path.Combine(root, "bench", "scenarios", "s1", "request.json")
        let children = new System.Collections.Generic.List<Proc.ChildProcess>()

        try
            let mockPort = Proc.findFreePort ()

            let mock =
                startReady
                    root
                    "mock"
                    mockExecutable
                    [ "--port"; string mockPort; "--ttfb"; "0"; "--inter-event"; "0"; "--scenarios"; Path.Combine(root, "bench", "scenarios") ]
                    mockPort

            children.Add mock

            let runLoad (target: string) (url: string) : JsonDocument =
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
                      mockBearer ]

                let result = Proc.runCapture root [] (Some(TimeSpan.FromMinutes 20.0)) loadExecutable arguments

                if result.ExitCode <> 0 then
                    failwithf
                        "load client failed for %s (%d):%s%s"
                        target
                        result.ExitCode
                        Environment.NewLine
                        (String.Join(Environment.NewLine, Output.failLines (Output.combined result.Stdout result.Stderr)))

                readLoadResult result.Stdout

            let loads = ResizeArray<string * JsonDocument>()

            if List.contains "direct" options.Targets then
                loads.Add("direct", runLoad "direct" (sprintf "http://127.0.0.1:%d/chat/completions" mockPort))

            if List.contains "ghcp" options.Targets then
                let ghcpPort = Proc.findFreePort ()

                let ghcp =
                    startReady
                        root
                        "ghcp"
                        ghcpExecutable
                        [ "start"
                          "--port"
                          string ghcpPort
                          "--github-token"
                          "mock-github-token"
                          "--github-api-base-url"
                          sprintf "http://127.0.0.1:%d" mockPort ]
                        ghcpPort

                children.Add ghcp
                loads.Add("ghcp", runLoad "ghcp" (sprintf "http://127.0.0.1:%d/chat/completions" ghcpPort))

            let lines = ResizeArray<string>()
            let mutable passed = true

            for target, document in loads do
                let measured = measuredRequests document
                let errorCount = errors document
                let targetPassed = measured >= minimumMeasuredRequests && measured >= options.Requests && errorCount = 0

                passed <- passed && targetPassed

                lines.Add(
                    sprintf
                        "%s: %d measured, %d errors, p50 %.1f us, p99 %.1f us%s"
                        target
                        measured
                        errorCount
                        (latency document "p50")
                        (latency document "p99")
                        (if targetPassed then "" else "  <-- below threshold")
                )

            let resultPath = writeResult root options rid (List.ofSeq loads)
            lines.Add("result: " + Path.GetRelativePath(root, resultPath).Replace('\\', '/'))

            match
                loads |> Seq.tryFind (fun (target, _) -> target = "direct"),
                loads |> Seq.tryFind (fun (target, _) -> target = "ghcp")
            with
            | Some(_, direct), Some(_, ghcp) ->
                lines.Add(
                    sprintf
                        "overhead: p50 %.1f us, p99 %.1f us"
                        (latency ghcp "p50" - latency direct "p50")
                        (latency ghcp "p99" - latency direct "p99")
                )
            | _ -> ()

            for _, document in loads do
                document.Dispose()

            { ResultPath = resultPath
              Passed = passed
              Lines = List.ofSeq lines }
        finally
            for child in children do
                Proc.stopChild child
