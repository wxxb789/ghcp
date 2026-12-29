namespace Ghcp.Harness

module BenchProcesses =

    open System
    open System.Globalization
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json

    type Target =
        | Direct
        | Ghcp
        | Node
        | Bun

    type BenchArtifacts =
        { Mock: string
          Ghcp: string
          Load: string }

    let targetName =
        function
        | Direct -> "direct"
        | Ghcp -> "ghcp"
        | Node -> "node"
        | Bun -> "bun"

    let allTargets = [ Direct; Ghcp; Node; Bun ]

    let loadArtifacts (root: string) (reuse: bool) : BenchArtifacts =
        let projects = Publish.allProjects
        let published =
            if reuse then
                Publish.reusableArtifacts root (Host.hostRuntimeIdentifier ()) projects
            else
                Publish.publishProjects root (Host.hostRuntimeIdentifier ()) projects
        let executable project =
            (published |> List.find (fun artifact -> artifact.Project = project)).Executable
        { Mock = executable "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj"
          Ghcp = executable "src/Ghcp/Ghcp.csproj"
          Load = executable "tools/Ghcp.LoadClient/Ghcp.LoadClient.csproj" }

    type Isolation =
        { RunDirectory: string
          Home: string
          AppDirectory: string
          RedirectedVariables: string list
          AbsoluteCandidates: (string * bool) list
          PathRemovedDirectories: int
          QueueConcurrency: int }

    type MockProcess =
        { Child: Proc.ChildProcess
          Port: int
          Url: string
          CaPath: string
          CaptureDirectory: string }

    type RuntimeStatsSnapshot =
        { AllocatedBytes: int64
          Gen0: int
          Gen1: int
          Gen2: int
          GcPauseMs: float
          WorkingSetBytes: int64 }

    let private absoluteVscodeCandidates =
        [ "/usr/share/code/resources/app/package.json"
          "/usr/share/code-insiders/resources/app/package.json"
          "/var/lib/flatpak/app/com.visualstudio.code/current/active/files/extra/vscode/resources/app/package.json"
          "/Applications/Visual Studio Code.app/Contents/Resources/app/package.json"
          "/Applications/Visual Studio Code - Insiders.app/Contents/Resources/app/package.json" ]

    let private codeExecutableNames =
        [ "code"
          "code.cmd"
          "code.exe"
          "code.sh"
          "code-insiders"
          "code-insiders.cmd"
          "code-insiders.exe"
          "code-insiders.sh"
          "code-oss"
          "code-oss.cmd"
          "code-oss.exe" ]

    /// Splits PATH on the platform separator through a char loop and drops every directory that
    /// contains a `code*` executable, so neither proxy can find an editor by command lookup.
    let sanitizePath (rawPath: string) : string * int =
        let segments = ResizeArray<string>()
        let builder = StringBuilder()
        use reader = new StringReader(rawPath)
        let mutable code = reader.Read()
        while code >= 0 do
            let character = char code
            if character = Path.PathSeparator then
                segments.Add(builder.ToString())
                builder.Clear() |> ignore
            else
                builder.Append(character) |> ignore
            code <- reader.Read()
        segments.Add(builder.ToString())
        let hasCode (directory: string) =
            if String.IsNullOrWhiteSpace directory then
                false
            else
                codeExecutableNames
                |> List.exists (fun name -> File.Exists(Path.Combine(directory, name)))
        let kept =
            segments
            |> Seq.filter (fun directory -> not (String.IsNullOrWhiteSpace directory) && not (hasCode directory))
            |> Seq.toList
        let removed = segments |> Seq.filter (fun directory -> not (String.IsNullOrWhiteSpace directory) && hasCode directory) |> Seq.length
        let result = new StringBuilder()
        for index in 0 .. kept.Length - 1 do
            if index > 0 then
                result.Append(Path.PathSeparator) |> ignore
            result.Append(kept.[index]) |> ignore
        result.ToString(), removed

    let private writeConcurrencyConfig (path: string) (concurrency: int) : unit =
        let directory = Path.GetDirectoryName path
        if not (String.IsNullOrEmpty directory) then
            Directory.CreateDirectory directory |> ignore
        File.WriteAllText(path, sprintf "{\"upstreamQueueConcurrency\":%d}\n" concurrency)

    /// Creates the rule-3 isolated environment: temp HOME and Windows/XDG roots, a PATH
    /// without code* executables, GHCP_HOME and the ghc-proxy app dir under the temp HOME.
    let createIsolation (runDirectory: string) (queueConcurrency: int) : Isolation =
        let home = Path.Combine(runDirectory, "home")
        let directories =
            [ home
              Path.Combine(runDirectory, "localappdata")
              Path.Combine(runDirectory, "appdata")
              Path.Combine(runDirectory, "programfiles")
              Path.Combine(runDirectory, "programfilesx86")
              Path.Combine(runDirectory, "xdg-data")
              Path.Combine(runDirectory, "xdg-config")
              Path.Combine(runDirectory, "xdg-cache")
              Path.Combine(runDirectory, "tmp")
              Path.Combine(runDirectory, "bin")
              Path.Combine(home, "ghcp-home")
              Path.Combine(home, ".local", "share", "ghc-proxy") ]
        for directory in directories do
            Directory.CreateDirectory directory |> ignore
        let appDirectory = Path.Combine(home, "ghcp-home")
        writeConcurrencyConfig (Path.Combine(appDirectory, "config.json")) queueConcurrency
        writeConcurrencyConfig (Path.Combine(home, ".local", "share", "ghc-proxy", "config.json")) queueConcurrency
        let originalPath = Environment.GetEnvironmentVariable "PATH" |> Option.ofObj |> Option.defaultValue ""
        let _, removed = sanitizePath originalPath
        { RunDirectory = runDirectory
          Home = home
          AppDirectory = appDirectory
          RedirectedVariables =
            [ "HOME"
              "USERPROFILE"
              "LOCALAPPDATA"
              "APPDATA"
              "PROGRAMFILES"
              "PROGRAMFILES(X86)"
              "XDG_DATA_HOME"
              "XDG_CONFIG_HOME"
              "XDG_CACHE_HOME"
              "TMPDIR"
              "TEMP"
              "TMP"
              "PATH"
              "GHCP_HOME" ]
          AbsoluteCandidates = [ for path in absoluteVscodeCandidates -> path, File.Exists path ]
          PathRemovedDirectories = removed
          QueueConcurrency = queueConcurrency }

    let isolationEnvironment (isolation: Isolation) (target: Target) (caPath: string) (frontPort: int) : (string * string option) list =
        let home = isolation.Home
        let cleared =
            [ "GHCP_EDITOR_VERSION_URL", None
              "GHCP_EDITOR_VERSION_LOCAL_PROBE", None
              "GHCP_GITHUB_TOKEN", None
              "GH_TOKEN", None
              "GITHUB_TOKEN", None
              "GHCP_USE_ENV_PROXY", None
              "GHCP_EXTRA_CA_CERTS", None
              "NODE_USE_ENV_PROXY", None
              "NODE_EXTRA_CA_CERTS", None
              "NODE_OPTIONS", None
              "GHC_MSC_AUTH_EXE", None
              "HTTPS_PROXY", None
              "HTTP_PROXY", None
              "ALL_PROXY", None
              "NO_PROXY", None ]
        let baseEnvironment =
            [ "HOME", Some home
              "USERPROFILE", Some home
              "LOCALAPPDATA", Some(Path.Combine(isolation.RunDirectory, "localappdata"))
              "APPDATA", Some(Path.Combine(isolation.RunDirectory, "appdata"))
              "PROGRAMFILES", Some(Path.Combine(isolation.RunDirectory, "programfiles"))
              "PROGRAMFILES(X86)", Some(Path.Combine(isolation.RunDirectory, "programfilesx86"))
              "XDG_DATA_HOME", Some(Path.Combine(isolation.RunDirectory, "xdg-data"))
              "XDG_CONFIG_HOME", Some(Path.Combine(isolation.RunDirectory, "xdg-config"))
              "XDG_CACHE_HOME", Some(Path.Combine(isolation.RunDirectory, "xdg-cache"))
              "TMPDIR", Some(Path.Combine(isolation.RunDirectory, "tmp"))
              "TEMP", Some(Path.Combine(isolation.RunDirectory, "tmp"))
              "TMP", Some(Path.Combine(isolation.RunDirectory, "tmp"))
              "PATH", Some(fst (sanitizePath (Environment.GetEnvironmentVariable "PATH" |> Option.ofObj |> Option.defaultValue "")))
              "GHCP_HOME", Some isolation.AppDirectory
              "NO_PROXY", Some "127.0.0.1,localhost"
              "no_proxy", Some "127.0.0.1,localhost"
              "HTTPS_PROXY", Some(sprintf "http://127.0.0.1:%d" frontPort)
              "https_proxy", Some(sprintf "http://127.0.0.1:%d" frontPort) ]
        let targetEnvironment =
            match target with
            | Direct -> []
            | Ghcp ->
                [ "GHCP_USE_ENV_PROXY", Some "1"
                  "GHCP_EXTRA_CA_CERTS", Some caPath ]
            | Node ->
                [ "NODE_USE_ENV_PROXY", Some "1"
                  "NODE_EXTRA_CA_CERTS", Some caPath ]
            | Bun ->
                [ ("NODE_EXTRA_CA_CERTS", Some caPath) ]
        cleared @ baseEnvironment @ targetEnvironment

    let startMock
        (root: string)
        (mockExecutable: string)
        (scenariosDirectory: string)
        (runDirectory: string)
        (tlsDirectory: string)
        (frontPort: int)
        (capture: bool)
        (stampEvents: bool)
        (interEventMs: int)
        : MockProcess =
        let captureDirectory = Path.Combine(runDirectory, "capture")
        if capture then
            Directory.CreateDirectory captureDirectory |> ignore
        let port = Proc.findFreePort ()
        let url = sprintf "http://127.0.0.1:%d" port
        let arguments =
            [ "--port"; string port
              "--ttfb"; "0"
              "--inter-event"; string interEventMs
              "--scenarios"; scenariosDirectory
              "--api-base"; url
              "--tls-front"; string frontPort
              "--tls-dir"; tlsDirectory
              "--bench-model-limits" ]
            @ (if capture then [ "--capture"; captureDirectory ] else [])
            @ (if stampEvents then [ "--stamp-events" ] else [])
        let child =
            Proc.startReady
                root
                "mock"
                []
                (Proc.publishedExecutable root mockExecutable)
                arguments
                port
        { Child = child
          Port = port
          Url = url
          CaPath = Path.Combine(tlsDirectory, "ca-a.pem")
          CaptureDirectory = captureDirectory }

    let stopMock (mock: MockProcess) : unit = Proc.stopChild mock.Child

    let startProxy
        (root: string)
        (ghcpExecutable: string)
        (target: Target)
        (isolation: Isolation)
        (caPath: string)
        (frontPort: int)
        (port: int)
        (runtimeStats: bool)
        (traceGc: bool)
        : Proc.ChildProcess =
        let environment = isolationEnvironment isolation target caPath frontPort
        let entry = BenchBaseline.entryScript root
        match target with
        | Direct -> failwith "direct target has no proxy process"
        | Ghcp ->
            let arguments =
                [ "start"
                  "--port"; string port
                  "--github-token"; "mock-github-token" ]
                @ (if runtimeStats then [ "--runtime-stats" ] else [])
            Proc.startReady
                root
                "ghcp"
                environment
                (Proc.publishedExecutable root ghcpExecutable)
                arguments
                port
        | Node ->
            let arguments =
                [ "start"
                  "--port"; string port
                  "--github-token"; "mock-github-token" ]
            let full = [ yield! (if traceGc then [ "--trace-gc" ] else []); yield entry; yield! arguments ]
            Proc.startReady root "node" environment "node" full port
        | Bun ->
            let arguments =
                [ entry
                  "start"
                  "--port"; string port
                  "--github-token"; "mock-github-token" ]
            Proc.startReady root "bun" environment "bun" arguments port

    let stopProxy (child: Proc.ChildProcess) : unit = Proc.stopChild child

    let runtimeVersions (root: string) : Map<string, string> =
        let parseVersion (target: Target) (line: string) =
            try
                use document = JsonDocument.Parse line
                BenchJson.stringValue (BenchJson.tryProperty "version" document.RootElement)
                |> Option.map (fun version -> targetName target, version)
            with :? JsonException ->
                None
        let entries =
            [ match
                  (try
                       let result =
                           Proc.runCapture
                               root
                               DotNet.environment
                               (Some(TimeSpan.FromSeconds 20.0))
                               "node"
                               [ "-p"; "JSON.stringify({version:process.version})" ]
                       if result.ExitCode = 0 then Some result.Stdout else None
                   with _ ->
                       None)
                  |> Option.bind (parseVersion Node) with
              | Some entry -> yield entry
              | None -> ()
              match
                  (try
                       let result =
                           Proc.runCapture
                               root
                               DotNet.environment
                               (Some(TimeSpan.FromSeconds 20.0))
                               "bun"
                               [ "-e"; "console.log(JSON.stringify({version:Bun.version}))" ]
                       if result.ExitCode = 0 then Some result.Stdout else None
                   with _ ->
                       None)
                  |> Option.bind (parseVersion Bun) with
              | Some entry -> yield entry
              | None -> () ]
        Map.ofList entries

    let fetchRuntimeStats (port: int) : RuntimeStatsSnapshot option =
        try
            use client = new HttpClient()
            client.Timeout <- TimeSpan.FromSeconds 5.0
            let text = client.GetStringAsync(sprintf "http://127.0.0.1:%d/_ghcp/runtime-stats" port).GetAwaiter().GetResult()
            use document = JsonDocument.Parse text
            let rootElement = document.RootElement
            match
                BenchJson.int64Value (BenchJson.tryProperty "allocated_bytes" rootElement),
                BenchJson.intValue (BenchJson.tryProperty "gen0" rootElement),
                BenchJson.intValue (BenchJson.tryProperty "gen1" rootElement),
                BenchJson.intValue (BenchJson.tryProperty "gen2" rootElement),
                BenchJson.doubleValue (BenchJson.tryProperty "gc_pause_ms" rootElement),
                BenchJson.int64Value (BenchJson.tryProperty "working_set_bytes" rootElement)
            with
            | Some allocated, Some gen0, Some gen1, Some gen2, Some pause, Some workingSet ->
                Some
                    { AllocatedBytes = allocated
                      Gen0 = gen0
                      Gen1 = gen1
                      Gen2 = gen2
                      GcPauseMs = pause
                      WorkingSetBytes = workingSet }
            | _ -> None
        with _ ->
            None

    let processWorkingSet (child: Proc.ChildProcess) : int64 option =
        try
            child.Process.Refresh()
            Some child.Process.WorkingSet64
        with _ ->
            None

    let processCpuMs (child: Proc.ChildProcess) : float option =
        try
            child.Process.Refresh()
            Some child.Process.TotalProcessorTime.TotalMilliseconds
        with _ ->
            None

    let private charList (text: string) : ResizeArray<char> =
        let buffer = ResizeArray<char>()
        use reader = new StringReader(text)
        let mutable code = reader.Read()
        while code >= 0 do
            buffer.Add(char code)
            code <- reader.Read()
        buffer

    let private containsSequence (line: ResizeArray<char>) (needle: ResizeArray<char>) (start: int) : bool =
        if start < 0 || start + needle.Count > line.Count then
            false
        else
            let mutable matched = true
            let mutable index = 0
            while matched && index < needle.Count do
                if line.[start + index] <> needle.[index] then
                    matched <- false
                index <- index + 1
            matched

    let private gcKeywords =
        [ charList "Scavenge"
          charList "Mark-Compact"
          charList "Mark-Sweep"
          charList "Minor Mark-Compact"
          charList "Minor Mark-Sweep" ]

    /// Parses one Node `--trace-gc` text (default V8 line form, e.g.
    /// `[pid] 52 ms: Scavenge 5.5 (7.6) -> 5.0 (7.9) MB, pooled: 0.0 MB, 1.13 / 0.00 ms ...`).
    /// Returns (GC count, total pause milliseconds).
    let parseTraceGcText (text: string) : int * float =
        let mutable count = 0
        let mutable pauseTotal = 0.0
        let processLine (lineChars: ResizeArray<char>) =
            if lineChars.Count > 0 then
                let line = lineChars
                let rec matchesAny (needles: ResizeArray<char> list) =
                    match needles with
                    | [] -> false
                    | needle :: rest ->
                        let mutable start = 0
                        let mutable found = false
                        let limit = line.Count - needle.Count
                        while not found && start <= limit do
                            if containsSequence line needle start then
                                found <- true
                            start <- start + 1
                        found || matchesAny rest
                let keyword = matchesAny gcKeywords
                if keyword then
                    count <- count + 1
                    let mutable slash = -1
                    let mutable index = 0
                    while slash < 0 && index < line.Count do
                        if line.[index] = '/' then
                            slash <- index
                        index <- index + 1
                    if slash > 0 then
                        let mutable start = slash - 1
                        while start >= 0 && line.[start] = ' ' do
                            start <- start - 1
                        let mutable numberStart = start
                        let mutable valid = true
                        let mutable digit = true
                        while digit && numberStart >= 0 do
                            let ch = line.[numberStart]
                            if (ch >= '0' && ch <= '9') || ch = '.' then
                                numberStart <- numberStart - 1
                            elif ch = ' ' then
                                digit <- false
                            else
                                valid <- false
                                digit <- false
                        let numberEnd = start
                        let first = numberStart + 1
                        if valid && first <= numberEnd then
                            let builder = StringBuilder()
                            for position in first .. numberEnd do
                                builder.Append(line.[position]) |> ignore
                            match Double.TryParse(builder.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture) with
                            | true, value when value >= 0.0 -> pauseTotal <- pauseTotal + value
                            | _ -> ()
        use reader = new StringReader(text)
        let current = ResizeArray<char>()
        let mutable code = reader.Read()
        while code >= 0 do
            let character = char code
            if character = '\n' then
                if current.Count > 0 && current.[current.Count - 1] = '\r' then
                    current.RemoveAt(current.Count - 1)
                processLine current
                current.Clear()
            else
                current.Add(character)
            code <- reader.Read()
        if current.Count > 0 then
            if current.[current.Count - 1] = '\r' then
                current.RemoveAt(current.Count - 1)
            processLine current
        count, pauseTotal

    type AffinityPlan =
        { Applied: bool
          ProxyCores: int list
          MockCores: int list
          ClientCores: int list
          Reason: string }

    let affinityMask (cores: int list) : nativeint =
        cores
        |> List.fold (fun mask core -> mask ||| (1L <<< core)) 0L
        |> nativeint

    let planAffinity (proxyCores: int) : AffinityPlan =
        let logical = Environment.ProcessorCount
        let supported = OperatingSystem.IsWindows() || OperatingSystem.IsLinux()
        if proxyCores <= 0 then
            { Applied = false
              ProxyCores = []
              MockCores = []
              ClientCores = []
              Reason = "disabled" }
        elif not supported then
            { Applied = false
              ProxyCores = []
              MockCores = []
              ClientCores = []
              Reason = "unsupported platform" }
        elif logical < proxyCores + 2 then
            { Applied = false
              ProxyCores = []
              MockCores = []
              ClientCores = []
              Reason = sprintf "fewer than %d logical cores" (proxyCores + 2) }
        else
            { Applied = true
              ProxyCores = [ 0 .. proxyCores - 1 ]
              MockCores = [ proxyCores ]
              ClientCores = [ proxyCores + 1 .. logical - 1 ]
              Reason = "disjoint processor masks" }
