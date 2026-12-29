namespace Ghcp.Harness

module BenchColdStart =

    open System
    open System.Buffers
    open System.Diagnostics
    open System.Globalization
    open System.IO
    open System.Net
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Net.Sockets
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json
    open System.Threading

    type ColdStartOptions =
        { Targets: string list
          Runs: int
          SkipPublish: bool
          TimeoutSeconds: int
          Phases: bool }

    type ColdStartOutcome =
        { Passed: bool
          Lines: string list }

    let private mockBearer = "mock-copilot-token-0001"

    let private round3 (value: float) : float = Math.Round(value, 3)

    /// Polls a loopback connect with a 1 ms wait; a blocking TcpClient.Connect to a closed Windows
    /// port can stall for hundreds of milliseconds, which would mask the proxy's real startup time.
    let private tryConnect (port: int) : TcpClient option =
        let probe = new TcpClient()
        try
            let endpoint = IPEndPoint(IPAddress.Loopback, port)
            let socket = probe.Client
            let result = socket.BeginConnect(endpoint, null, null)
            if result.AsyncWaitHandle.WaitOne(1) then
                socket.EndConnect(result)
                Some probe
            else
                probe.Dispose()
                None
        with _ ->
            probe.Dispose()
            None

    let private spinWaitOneMs () : unit =
        let deadline = Stopwatch.GetTimestamp() + int64 (float Stopwatch.Frequency / 1000.0)
        while Stopwatch.GetTimestamp() < deadline do
            Thread.SpinWait(50)

    let private sendFirstRequest
        (client: HttpClient)
        (port: int)
        (body: byte[])
        : int =
        let url = sprintf "http://127.0.0.1:%d/chat/completions" port
        use content = new ByteArrayContent(body)
        content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
        use request = new HttpRequestMessage(HttpMethod.Post, url)
        request.Content <- content
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + mockBearer) |> ignore
        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        use stream = response.Content.ReadAsStream()
        let buffer = ArrayPool<byte>.Shared.Rent 65536
        try
            while stream.Read(buffer, 0, buffer.Length) > 0 do
                ()
        finally
            ArrayPool<byte>.Shared.Return buffer
        int response.StatusCode

    let private measureSpawn
        (root: string)
        (artifacts: BenchProcesses.BenchArtifacts)
        (mock: BenchProcesses.MockProcess)
        (target: BenchProcesses.Target)
        (runDirectory: string)
        (frontPort: int)
        (requestBody: byte[])
        (timeoutSeconds: int)
        (client: HttpClient)
        : float option * float option * string option =
        let isolation = BenchProcesses.createIsolation runDirectory 1
        let port = Proc.findFreePort ()
        let env = BenchProcesses.isolationEnvironment isolation target mock.CaPath frontPort
        let entry = BenchBaseline.entryScript root
        let stopwatch = Stopwatch.StartNew()
        let child =
            try
                match target with
                | BenchProcesses.Ghcp ->
                    Some(
                        Proc.startBackgroundLogged
                            root
                            "cold-ghcp"
                            env
                            (Proc.publishedExecutable root artifacts.Ghcp)
                            [ "start"; "--port"; string port; "--github-token"; "mock-github-token" ])
                | BenchProcesses.Node ->
                    Some(
                        Proc.startBackgroundLogged
                            root
                            "cold-node"
                            env
                            "node"
                            [ entry; "start"; "--port"; string port; "--github-token"; "mock-github-token" ])
                | BenchProcesses.Bun ->
                    Some(
                        Proc.startBackgroundLogged
                            root
                            "cold-bun"
                            env
                            "bun"
                            [ entry; "start"; "--port"; string port; "--github-token"; "mock-github-token" ])
                | BenchProcesses.Direct -> None
            with ex ->
                failwithf "failed to spawn %s: %s" (BenchProcesses.targetName target) ex.Message
        match child with
        | None -> None, Some nan, Some "direct target has no process"
        | Some childProcess ->
            let deadline = stopwatch.Elapsed.TotalSeconds + float timeoutSeconds
            let mutable result: float option = None
            let mutable accepted: float option = None
            let mutable failure: string option = None
            while result.IsNone && failure.IsNone && stopwatch.Elapsed.TotalSeconds < deadline do
                match tryConnect port with
                | Some probe ->
                    probe.Dispose()
                    if accepted.IsNone then
                        accepted <- Some stopwatch.Elapsed.TotalMilliseconds
                    try
                        let status = sendFirstRequest client port requestBody
                        if status = 200 then
                            result <- Some stopwatch.Elapsed.TotalMilliseconds
                        else
                            failure <- Some(sprintf "first response status %d" status)
                    with ex ->
                        failure <- Some ex.Message
                | None -> ()
                if result.IsNone && failure.IsNone then
                    spinWaitOneMs ()
            if stopwatch.Elapsed.TotalSeconds >= deadline && result.IsNone then
                if failure.IsNone then failure <- Some "timeout"
            Proc.stopChild childProcess
            accepted, result, failure

    let private fingerprint (root: string) (options: ColdStartOptions) (runtimes: Map<string, string>) : string =
        let requestHash =
            SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "bench", "scenarios", "s1", "request.json")))
            |> Convert.ToHexStringLower
        let text =
            String.Join(
                "\n",
                [ "schema=2"
                  "kind=cold-start"
                  "scenario=S1"
                  "runs=" + string options.Runs
                  "source_commit=" + Repo.headSha root
                  "dirty=" + string (Repo.isDirty root)
                  "request_sha256=" + requestHash
                  "runtimes=" + String.Join(",", runtimes |> Map.toSeq |> Seq.map (fun (name, version) -> name + "=" + version)) ])
        SHA256.HashData(Encoding.UTF8.GetBytes text) |> Convert.ToHexStringLower

    /// The JSON fields `--phases` adds for one target. Empty without the flag, so a normal run's
    /// row stays byte-identical to the rows written before the flag existed.
    let acceptFields (phases: bool) (acceptSamples: ResizeArray<float>) : (string * float) list =
        if not phases || acceptSamples.Count = 0 then
            []
        else
            let sorted = acceptSamples |> Seq.sort |> Array.ofSeq
            [ "accept_p50_ms", BenchStatistics.quantileSorted 0.5 sorted
              "accept_p95_ms", BenchStatistics.quantileSorted 0.95 sorted
              "accept_min_ms", sorted[0] ]

    let run (root: string) (options: ColdStartOptions) : ColdStartOutcome =
        if options.Runs < 1 then
            failwith "bench cold-start needs --runs >= 1"
        if options.TimeoutSeconds < 1 then
            failwith "bench cold-start needs --timeout >= 1"
        let requested =
            if options.Targets = [ "all" ] then [ "ghcp"; "node"; "bun" ]
            else options.Targets
        for name in requested do
            if name <> "ghcp" && name <> "node" && name <> "bun" then
                failwithf "cold-start target must be ghcp, node or bun (got %s)" name
        if requested |> List.exists (fun name -> name = "node" || name = "bun") then
            if not (BenchBaseline.isInstalled root) then
                failwith "ghc-proxy baseline is not installed; run `build.fsx bench baseline-setup`"
        let artifacts = BenchProcesses.loadArtifacts root options.SkipPublish
        let runtimes = BenchProcesses.runtimeVersions root
        let available =
            requested
            |> List.filter (fun name -> name <> "bun" || Map.containsKey "bun" runtimes)
        let unavailable =
            requested
            |> List.filter (fun name ->
                (name = "bun" && not (Map.containsKey "bun" runtimes)))
            |> List.map (fun name -> name, "bun not installed")
        let tempRoot = Path.Combine(Path.GetTempPath(), "ghcp-cold-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory tempRoot |> ignore
        let requestBody = File.ReadAllBytes(Path.Combine(root, "bench", "scenarios", "s1", "request.json"))
        let children = ResizeArray<Proc.ChildProcess>()
        let lines = ResizeArray<string>()
        let samplesByTarget = System.Collections.Generic.Dictionary<string, ResizeArray<float>>()
        let acceptByTarget = System.Collections.Generic.Dictionary<string, ResizeArray<float>>()
        let errorsByTarget = System.Collections.Generic.Dictionary<string, int>()
        let firstIsolation: BenchProcesses.Isolation option ref = ref None
        let mutable passed = true
        try
            let tlsDirectory = Path.Combine(tempRoot, "tls")
            Directory.CreateDirectory tlsDirectory |> ignore
            let frontPort = Proc.findFreePort ()
            let mock =
                BenchProcesses.startMock
                    root
                    artifacts.Mock
                    (Path.Combine(root, "bench", "scenarios"))
                    (Path.Combine(tempRoot, "mock"))
                    tlsDirectory
                    frontPort
                    false
                    false
                    0
            children.Add mock.Child
            use handler = new SocketsHttpHandler(UseProxy = false, AutomaticDecompression = DecompressionMethods.None)
            use client = new HttpClient(handler, disposeHandler = false)
            client.Timeout <- TimeSpan.FromSeconds(float options.TimeoutSeconds)
            for name in available do
                let target =
                    match name with
                    | "ghcp" -> BenchProcesses.Ghcp
                    | "node" -> BenchProcesses.Node
                    | _ -> BenchProcesses.Bun
                let samples = ResizeArray<float>()
                let acceptSamples = ResizeArray<float>()
                let mutable errors = 0
                for runIndex in 1 .. options.Runs do
                    let runDirectory = Path.Combine(tempRoot, sprintf "%s-%d" name runIndex)
                    let isolation = BenchProcesses.createIsolation runDirectory 1
                    if firstIsolation.Value.IsNone then
                        firstIsolation.Value <- Some isolation
                    let accepted, measured, failure =
                        measureSpawn root artifacts mock target runDirectory frontPort requestBody options.TimeoutSeconds client
                    match accepted with
                    | Some value -> acceptSamples.Add value
                    | None -> ()
                    match measured, failure with
                    | Some value, None -> samples.Add value
                    | _, Some message ->
                        errors <- errors + 1
                        lines.Add(sprintf "%s run %d: FAIL (%s)" name runIndex message)
                    | _ ->
                        errors <- errors + 1
                        lines.Add(sprintf "%s run %d: FAIL (no measurement)" name runIndex)
                samplesByTarget[name] <- samples
                acceptByTarget[name] <- acceptSamples
                errorsByTarget[name] <- errors
                if errors <> 0 || samples.Count <> options.Runs then
                    passed <- false
                let sorted = samples |> Seq.sort |> Array.ofSeq
                let p50 = if sorted.Length > 0 then BenchStatistics.quantileSorted 0.5 sorted else nan
                let p95 = if sorted.Length > 0 then BenchStatistics.quantileSorted 0.95 sorted else nan
                let minValue = if sorted.Length > 0 then sorted[0] else nan
                let maxValue = if sorted.Length > 0 then sorted[sorted.Length - 1] else nan
                lines.Add(
                    sprintf
                        "%s: %d runs, %d errors, p50 %.2f ms, p95 %.2f ms, min %.2f ms, max %.2f ms"
                        name
                        options.Runs
                        errors
                        p50
                        p95
                        minValue
                        maxValue)
                if options.Phases && acceptSamples.Count > 0 then
                    let acceptSorted = acceptSamples |> Seq.sort |> Array.ofSeq
                    lines.Add(
                        sprintf
                            "%s: spawn->accept p50 %.2f ms, p95 %.2f ms (includes token/catalog/editor startup before the listener binds); accept->first 200 p50 %.2f ms"
                            name
                            (BenchStatistics.quantileSorted 0.5 acceptSorted)
                            (BenchStatistics.quantileSorted 0.95 acceptSorted)
                            (p50 - BenchStatistics.quantileSorted 0.5 acceptSorted))
            for (name, reason) in unavailable do
                lines.Add(sprintf "%s: n/a (%s)" name reason)
            let directory = Path.Combine(root, "bench", "results")
            Directory.CreateDirectory directory |> ignore
            let dirty = Repo.isDirty root
            let fileName =
                sprintf
                    "%s-%s%s-%s-coldstart.json"
                    (DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    (Repo.shortSha root)
                    (if dirty then "-dirty" else "")
                    (Host.machineLabel())
            let path = Path.Combine(directory, fileName)
            use stream = new MemoryStream()
            do
                let mutable writerOptions = JsonWriterOptions()
                writerOptions.Indented <- true
                use writer = new Utf8JsonWriter(stream, writerOptions)
                writer.WriteStartObject()
                writer.WriteNumber("schema_version", 2)
                writer.WriteString("kind", "cold-start")
                writer.WriteString("fingerprint", fingerprint root options runtimes)
                writer.WriteStartObject "source"
                writer.WriteString("commit", Repo.headSha root)
                writer.WriteBoolean("dirty", dirty)
                writer.WriteEndObject()
                writer.WriteString("scenario", "S1")
                writer.WriteNumber("runs", options.Runs)
                writer.WriteStartObject "settings"
                writer.WriteNumber("queue_concurrency", 1)
                writer.WriteNumber("timeout_seconds", options.TimeoutSeconds)
                // The flag adds only optional fields: a run without --phases must not change the row.
                if options.Phases then
                    writer.WriteBoolean("phases", true)
                writer.WriteStartObject "mock"
                writer.WriteNumber("ttfb_ms", 0)
                writer.WriteNumber("inter_event_ms", 0)
                writer.WriteEndObject()
                writer.WriteEndObject()
                writer.WriteString("runtime_identifier", Host.hostRuntimeIdentifier ())
                writer.WriteString("machine", Host.machineLabel())
                writer.WriteString("os", Host.osLabel())
                writer.WriteNumber("logical_cores", Host.logicalCores())
                writer.WriteString("dotnet_version", Environment.Version.ToString())
                writer.WriteStartObject "runtimes"
                for pair in runtimes |> Map.toSeq |> Seq.sortBy fst do
                    writer.WriteString(fst pair, snd pair)
                writer.WriteEndObject()
                match firstIsolation.Value with
                | Some isolation ->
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
                | None -> ()
                writer.WriteStartObject "targets"
                for name in available do
                    let samples = samplesByTarget[name] |> Seq.sort |> Array.ofSeq
                    writer.WriteStartObject name
                    writer.WriteNumber("runs", samples.Length)
                    writer.WriteNumber("errors", errorsByTarget[name])
                    writer.WriteStartArray "samples_ms"
                    for sample in samples do
                        writer.WriteNumberValue(round3 sample)
                    writer.WriteEndArray()
                    if samples.Length > 0 then
                        writer.WriteNumber("p50_ms", round3 (BenchStatistics.quantileSorted 0.5 samples))
                        writer.WriteNumber("p95_ms", round3 (BenchStatistics.quantileSorted 0.95 samples))
                        writer.WriteNumber("min_ms", round3 samples[0])
                        writer.WriteNumber("max_ms", round3 samples[samples.Length - 1])
                    for (field, value) in acceptFields options.Phases acceptByTarget[name] do
                        writer.WriteNumber(field, round3 value)
                    writer.WriteEndObject()
                for (name, reason) in unavailable do
                    writer.WriteStartObject name
                    writer.WriteString("status", "n/a")
                    writer.WriteString("reason", reason)
                    writer.WriteEndObject()
                writer.WriteEndObject()
                writer.WriteEndObject()
            File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()) + "\n")
            lines.Add(sprintf "result: bench/results/%s" (Path.GetFileName path))
            { Passed = passed
              Lines = List.ofSeq lines }
        finally
            for child in children do
                Proc.stopChild child
            try
                if Directory.Exists tempRoot then
                    Directory.Delete(tempRoot, recursive = true)
            with _ ->
                ()
