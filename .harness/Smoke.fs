namespace Ghcp.Harness

module Smoke =

    open System
    open System.Collections.Concurrent
    open System.Diagnostics
    open System.IO
    open System.Net
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Net.Sockets
    open System.Security.Cryptography
    open System.Security.AccessControl
    open System.Security.Principal
    open System.Text
    open System.Text.Json
    open System.Threading
    open System.Threading.Tasks

    type SmokeCase =
        { Name: string
          Passed: bool
          Detail: string }

    type private HttpResult =
        { Status: int
          Body: byte[]
          MediaType: string }

    let private mockErrorBody : byte[] =
        Encoding.UTF8.GetBytes("""{"error":{"message":"mock upstream error","type":"upstream_error"}}""")

    let private streamDone : byte[] = Encoding.UTF8.GetBytes("data: [DONE]\n\n")
    let private timeout = TimeSpan.FromSeconds 30.0

    let private createClient () : HttpClient =
        let handler = new SocketsHttpHandler()
        handler.UseProxy <- false
        handler.AutomaticDecompression <- DecompressionMethods.All
        let client = new HttpClient(handler, disposeHandler = true)
        client.Timeout <- TimeSpan.FromMinutes 5.0
        client

    let private jsonPost (url: string) (body: byte[]) =
        let request = new HttpRequestMessage(HttpMethod.Post, url)
        let content = new ByteArrayContent(body)
        content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
        request.Content <- content
        request

    let private post (client: HttpClient) (url: string) (body: byte[]) : HttpResult =
        use request = jsonPost url body
        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()

        { Status = int response.StatusCode
          Body = bytes
          MediaType =
            match response.Content.Headers.ContentType with
            | null -> ""
            | contentType -> defaultArg (Option.ofObj contentType.MediaType) "" }

    let private postControl (client: HttpClient) (url: string) (json: string) : unit =
        let result = post client url (Encoding.UTF8.GetBytes json)

        if result.Status <> 204 then
            failwithf "mock control endpoint returned %d" result.Status

    let private truncate (bytes: byte[]) : string =
        let text = Encoding.UTF8.GetString(bytes)

        if text.Length <= 160 then
            text
        else
            text.Substring(0, 160) + "..."

    let private bytesEqual (left: byte[]) (right: byte[]) : bool = left.AsSpan().SequenceEqual right

    let private endsWithDone (body: byte[]) = body.AsSpan().EndsWith(streamDone.AsSpan())

    let private localUrl port = sprintf "http://127.0.0.1:%d" port

    let private mockStartArgs mockPort =
        [ "--github-token"; "mock-github-token"
          "--github-api-base-url"; localUrl mockPort
          "--github-base-url"; localUrl mockPort ]

    // Every ghcp process runs with the editor-version probe pointed at a loopback value, never the
    // default AUR URL: `off` unless the case probes the mock.
    let private editorOffEnv = [ ("GHCP_EDITOR_VERSION_URL", Some "off") ]

    let private editorMockEnv (mockUrl: string) =
        [ ("GHCP_EDITOR_VERSION_URL", Some(mockUrl + "/__mock/editor-version")) ]

    let private ghcpArguments port arguments = [ "start"; "--port"; string port ] @ arguments

    let private scenePath (root: string) (scenario: string) (fileName: string) : string =
        Path.Combine(root, "bench", "scenarios", scenario, fileName)

    let private startMock
        (root: string)
        (executable: string)
        (captureDirectory: string)
        (extraArguments: string list)
        : int * Proc.ChildProcess =
        let port = Proc.findFreePort ()
        let arguments = [ "--port"; string port; "--scenarios"; Path.Combine(root, "bench", "scenarios") ] @ extraArguments
        port, Proc.startReady root "mock" [ ("GHCP_MOCK_CAPTURE_DIR", Some captureDirectory) ] executable arguments port

    let private startGhcpWithEnv
        (root: string)
        (executable: string)
        (env: (string * string option) list)
        (arguments: string list)
        : int * Proc.ChildProcess =
        let port = Proc.findFreePort ()
        port, Proc.startReady root "ghcp" (editorOffEnv @ env) executable (ghcpArguments port arguments) port

    let private startGhcp (root: string) (executable: string) (mockPort: int) : int * Proc.ChildProcess =
        startGhcpWithEnv root executable [] (mockStartArgs mockPort)

    let private countCapturedPaths (captureDirectory: string) (expectedPath: string) : int =
        if not (Directory.Exists captureDirectory) then
            0
        else
            Directory.GetFiles(captureDirectory, "requests-*.jsonl")
            |> Array.sumBy (fun file ->
                File.ReadAllLines file
                |> Array.filter (fun line ->
                    if String.IsNullOrWhiteSpace line then
                        false
                    else
                        try
                            use doc = JsonDocument.Parse line
                            doc.RootElement.GetProperty("path").GetString() = expectedPath
                        with _ ->
                            false)
                |> Array.length)

    let private require condition detail = if not condition then failwith detail

    let private waitUntil (clock: Stopwatch) (predicate: unit -> bool) =
        let mutable ready = predicate ()
        while not ready && clock.Elapsed < timeout do
            Task.Delay(20).GetAwaiter().GetResult()
            ready <- predicate ()

        ready && clock.Elapsed < timeout

    let private recordCase (results: ResizeArray<SmokeCase>) name action =
        let passed, detail =
            try true, action ()
            with ex -> false, ex.Message

        results.Add { Name = name; Passed = passed; Detail = detail }

    let private withChild (child: Proc.ChildProcess) action =
        try action child
        finally Proc.stopChild child

    let private withObservedGhcp root executable env arguments newGroup action =
        let port = Proc.findFreePort ()
        let stdout, stderr = ConcurrentQueue<string>(), ConcurrentQueue<string>()
        let observe isStdout line = (if isStdout then stdout else stderr).Enqueue line
        let child = Proc.startBackgroundObserved root "ghcp" env executable (ghcpArguments port arguments) newGroup observe
        withChild child (fun child -> action port child stdout stderr)

    let private writeConfig home (json: string) bom =
        let config = Path.Combine(home, "config.json")
        Directory.CreateDirectory home |> ignore
        File.WriteAllText(config, json, UTF8Encoding(bom))

        if OperatingSystem.IsWindows() then
            use identity = WindowsIdentity.GetCurrent()
            let currentUser = identity.User
            let systemSid = SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)

            // Reproduce the exact protected DACL the product's WindowsOwnerOnlyFileStore writes:
            // current user and SYSTEM only. icacls /inheritance:r leaves explicit ACEs copied from an
            // ancestor without auto-inheritance, which GitHub runners have.
            let directorySecurity = DirectorySecurity()
            directorySecurity.SetAccessRuleProtection(true, false)
            let inheritance = InheritanceFlags.ContainerInherit ||| InheritanceFlags.ObjectInherit

            for sid in [ currentUser; systemSid ] do
                directorySecurity.AddAccessRule(
                    FileSystemAccessRule(
                        sid,
                        FileSystemRights.FullControl,
                        inheritance,
                        PropagationFlags.None,
                        AccessControlType.Allow))

            FileSystemAclExtensions.SetAccessControl(DirectoryInfo(home), directorySecurity)

            let fileSecurity = FileSecurity()
            fileSecurity.SetAccessRuleProtection(true, false)

            for sid in [ currentUser; systemSid ] do
                fileSecurity.AddAccessRule(
                    FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow))

            FileSystemAclExtensions.SetAccessControl(FileInfo(config), fileSecurity)
        else
            let rw = UnixFileMode.UserRead ||| UnixFileMode.UserWrite
            File.SetUnixFileMode(home, rw ||| UnixFileMode.UserExecute)
            File.SetUnixFileMode(config, rw)

    let private get (client: HttpClient) url =
        use response = client.GetAsync(url: string).GetAwaiter().GetResult()
        require (response.StatusCode = HttpStatusCode.OK) (sprintf "GET %s returned %d" url (int response.StatusCode))
        response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult(), string response.Content.Headers.ContentType

    let private checkOperatorRoutes (client: HttpClient) proxyUrl mockUrl =
        let rootBody, rootType = get client proxyUrl
        require (Encoding.UTF8.GetString rootBody = "Server running" && rootType.StartsWith("text/plain", StringComparison.Ordinal)) "unexpected GET / response"

        let healthBody, _ = get client (proxyUrl + "/health")
        use healthDoc = JsonDocument.Parse healthBody
        let health = healthDoc.RootElement
        let version = health.GetProperty("version").GetString()
        require (health.GetProperty("status").GetString() = "ok"
                 && health.GetProperty("copilotToken").GetBoolean()
                 && health.GetProperty("modelsLoaded").GetBoolean()
                 && not (String.IsNullOrWhiteSpace version)) ("unexpected /health: " + truncate healthBody)

        let modelsBody, _ = get client (proxyUrl + "/models")
        let v1ModelsBody, _ = get client (proxyUrl + "/v1/models")
        require (bytesEqual modelsBody v1ModelsBody) "model aliases returned different bytes"
        use modelsDoc = JsonDocument.Parse modelsBody
        let models = modelsDoc.RootElement
        let entries = models.GetProperty("data").EnumerateArray() |> Seq.toArray
        let ids = entries |> Array.map (fun entry -> entry.GetProperty("id").GetString())
        require (models.GetProperty("object").GetString() = "list"
                 && not (models.GetProperty("has_more").GetBoolean())
                 && ids = [| "claude-opus-5.5"; "claude-sonnet-5"; "claude-sonnet-4.5" |]
                 && entries.[0].GetProperty("owned_by").GetString() = "Anthropic"
                 && not (fst (entries.[1].TryGetProperty("owned_by")))
                 && entries.[2].GetProperty("owned_by").ValueKind = JsonValueKind.Null) ("unexpected models list: " + truncate modelsBody)

        get client (proxyUrl + "/token") |> ignore
        let usage, usageType = get client (proxyUrl + "/usage")
        let upstreamUsage, _ = get client (mockUrl + "/copilot_internal/user")
        require (usageType = "application/json; charset=utf-8" && bytesEqual usage upstreamUsage
                 && (Encoding.UTF8.GetString usage).Contains("\"overage_count\":1.0", StringComparison.Ordinal)) "usage did not preserve the mock bytes and content type"
        version

    let private awaitBanner (child: Proc.ChildProcess) (stdout: ConcurrentQueue<string>) =
        let complete () =
            stdout.ToArray() |> Array.exists (fun line -> line.StartsWith("    claude-haiku-*", StringComparison.Ordinal))

        let printed = waitUntil (Stopwatch.StartNew()) (fun () -> complete () || child.Process.HasExited)
        require (printed && complete () && not child.Process.HasExited) (sprintf "no startup banner (log %s)" child.LogPath)

    let private checkBanner (client: HttpClient) mockUrl port (child: Proc.ChildProcess)
                            (stdout: ConcurrentQueue<string>) (stderr: ConcurrentQueue<string>) =
        awaitBanner child stdout

        use tcp = new TcpClient()
        use connectTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds 250.0)
        tcp.ConnectAsync(IPAddress.Loopback, port, connectTimeout.Token).AsTask().GetAwaiter().GetResult()

        let proxyUrl = localUrl port
        let version = checkOperatorRoutes client proxyUrl mockUrl
        let banner =
            [| "ghcp v" + version; ""
               "  Account     default"; "  Endpoint    " + mockUrl; "  Local Proxy " + proxyUrl; ""
               "  Fallbacks"; "    claude-opus-*    -> claude-opus-5.5"
               "    claude-sonnet-*  -> claude-sonnet-5"; "    claude-haiku-*   -> claude-haiku-5.5" |]

        let printedBanner = stdout.ToArray() |> Array.take banner.Length
        require (printedBanner = banner) ("unexpected stdout banner: " + String.Join(" | ", printedBanner))
        let warnings = stderr.ToArray() |> Array.filter (fun line -> line.Contains("ghcp: warning:", StringComparison.Ordinal))
        require (warnings.Length = 1 && warnings.[0].Contains("invalid fields", StringComparison.Ordinal)
                 && warnings.[0].Contains("compactUseSmallModel", StringComparison.Ordinal)
                 && not (warnings.[0].Contains("unknown fields", StringComparison.Ordinal)))
            ("unexpected stderr warnings: " + String.Join(" | ", warnings))

        sprintf "one config warning, operator routes OK, TCP connected after banner: %s" (String.Join(" | ", banner |> Array.filter ((<>) "")))

    let private checkDrain root executable args env (client: HttpClient) mockUrl capture signal =
        Proc.withSignalConsole (fun () ->
            let newGroup = signal = Proc.CtrlBreak
            withObservedGhcp root executable env args newGroup (fun port child stdout _ ->
                awaitBanner child stdout
                let before = countCapturedPaths capture "/chat/completions"
                use request = jsonPost (localUrl port + "/chat/completions") (File.ReadAllBytes(scenePath root "s2" "request.json"))
                use startTimeout = new CancellationTokenSource(timeout)
                use response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, startTimeout.Token).GetAwaiter().GetResult()
                require (response.StatusCode = HttpStatusCode.OK) (sprintf "held S2 returned %d" (int response.StatusCode))
                require (waitUntil (Stopwatch.StartNew()) (fun () -> countCapturedPaths capture "/chat/completions" > before)) "mock did not receive S2"

                let clock = Stopwatch.StartNew()
                use drainTimeout = new CancellationTokenSource(timeout)
                let body = response.Content.ReadAsByteArrayAsync(drainTimeout.Token)
                let sent, attempt = Proc.sendShutdownSignal signal child
                require sent attempt

                try
                    let shutdownLine = "Shutting down gracefully..."
                    let stopping = waitUntil clock (fun () -> stdout.ToArray() |> Array.contains shutdownLine)
                    require stopping (sprintf "no shutdown line on stdout (log %s)" child.LogPath)
                    require (not body.IsCompleted) "S2 completed before the gate was released"
                    postControl client (mockUrl + "/__mock/release-stream") "{}"
                    let received = body.GetAwaiter().GetResult()
                    require (endsWithDone received) "S2 did not end in data: [DONE]"
                    child.Process.WaitForExitAsync(drainTimeout.Token).GetAwaiter().GetResult()
                    let code = child.Process.ExitCode
                    require (code = 0 && clock.Elapsed < timeout) (sprintf "exit %d after %.2f s" code clock.Elapsed.TotalSeconds)
                    sprintf "%s; stdout: %s; S2 [DONE]; exit %d in %.2f s" attempt shutdownLine code clock.Elapsed.TotalSeconds
                with ex ->
                    failwithf "%s; %s" attempt ex.Message))

    let private runGoal0004Cases root ghcpExecutable mockExecutable results =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0004-")
        let env home = [ "GHCP_HOME", Some home; "GHCP_USE_ENV_PROXY", None; "NO_COLOR", Some "1"
                         "GHCP_EDITOR_VERSION_URL", Some "off"
                         "MODEL_FALLBACK_CLAUDE_OPUS", None; "MODEL_FALLBACK_CLAUDE_SONNET", None; "MODEL_FALLBACK_CLAUDE_HAIKU", None ]

        try
            use client = createClient ()
            client.Timeout <- timeout
            let capture = Path.Combine(scratch.FullName, "capture")
            let proxyLog = Path.Combine(scratch.FullName, "proxy.jsonl")
            let proxyPort = Proc.findFreePort ()
            let mockPort, mock = startMock root mockExecutable capture [ "--connect-proxy"; string proxyPort; "--proxy-log"; proxyLog ]
            withChild mock (fun _ ->
                let mockUrl, args = localUrl mockPort, mockStartArgs mockPort
                let defaultEnv = env (Path.Combine(scratch.FullName, "default"))

                recordCase results "Goal 0004 BOM config, operator routes and banner" (fun () ->
                    let home = Path.Combine(scratch.FullName, "bom")
                    writeConfig home """{"compactUseSmallModel":"false","unknownKey":1}""" true
                    withObservedGhcp root ghcpExecutable (env home) args false (checkBanner client mockUrl))

                recordCase results "Goal 0004 config hard failures" (fun () ->
                    [ "accountRouting", """{"accountRouting":42}""", "accountRouting is invalid"
                      "gheDomain", """{"gheDomain":"example.ghe.com"}""", "gheDomain needs Goal 0013" ]
                    |> List.map (fun (key, json, error) ->
                        let home = Path.Combine(scratch.FullName, key)
                        writeConfig home json false
                        let run = Proc.runCapture root (env home) (Some timeout) ghcpExecutable (ghcpArguments (Proc.findFreePort ()) args)
                        require (run.ExitCode = 1 && run.Stderr.Contains(error, StringComparison.Ordinal))
                            (sprintf "%s: exit %d, stderr %s" key run.ExitCode (run.Stderr.Trim()))
                        sprintf "%s exit %d" key run.ExitCode)
                    |> String.concat "; ")

                recordCase results "Goal 0004 env proxy and NO_PROXY" (fun () ->
                    let authority = sprintf "127.0.0.1:%d" mockPort
                    let s1 = File.ReadAllBytes(scenePath root "s1" "request.json")
                    let checkProxy bypass =
                        File.WriteAllText(proxyLog, "")
                        let proxyEnv =
                            defaultEnv @ [ "http_proxy", None; "all_proxy", None; "ALL_PROXY", None; "no_proxy", None
                                           "GHCP_USE_ENV_PROXY", Some "1"; "HTTP_PROXY", Some(localUrl proxyPort); "NO_PROXY", bypass ]
                        let port, child = startGhcpWithEnv root ghcpExecutable proxyEnv args
                        withChild child (fun _ ->
                            let chat = post client (localUrl port + "/chat/completions") s1
                            require (chat.Status = 200) (sprintf "S1 returned %d (NO_PROXY=%A)" chat.Status bypass)
                            File.ReadAllLines proxyLog |> Array.map (fun line ->
                                use entry = JsonDocument.Parse line
                                entry.RootElement.GetProperty("authority").GetString()))

                    let proxied = checkProxy None
                    require (Array.contains authority proxied) (sprintf "proxy log missing %s: %A" authority proxied)
                    let bypassed = checkProxy (Some authority)
                    require (Array.isEmpty bypassed) (sprintf "proxy log not empty with NO_PROXY: %A" bypassed)
                    sprintf "S1 200 via %s (%d proxy entries); S1 200 with NO_PROXY (0 proxy entries)" authority proxied.Length))

            recordCase results "Goal 0004 held S2 graceful drain" (fun () ->
                let signals = if OperatingSystem.IsWindows() then [ Proc.CtrlBreak ] else [ Proc.Interrupt; Proc.Terminate ]
                // The gate is one-shot: run a fresh mock for each signal.
                let outcomes = signals |> List.map (fun signal ->
                    try
                        let capture = Path.Combine(scratch.FullName, string signal)
                        let port, mock = startMock root mockExecutable capture [ "--hold-stream" ]
                        let drainEnv = env (Path.Combine(scratch.FullName, "drain"))
                        let detail = withChild mock (fun _ ->
                            checkDrain root ghcpExecutable (mockStartArgs port) drainEnv client (localUrl port) capture signal)
                        true, detail
                    with ex -> false, sprintf "%O: %s" signal ex.Message)
                let detail = outcomes |> List.map snd |> String.concat "; "
                require (List.forall fst outcomes) detail
                detail)
        finally
            Directory.Delete(scratch.FullName, recursive = true)

    let private capturedEditorVersion (captureDirectory: string) (expectedPath: string) : string option =
        if not (Directory.Exists captureDirectory) then
            None
        else
            Directory.GetFiles(captureDirectory, "requests-*.jsonl")
            |> Array.collect File.ReadAllLines
            |> Array.choose (fun line ->
                if String.IsNullOrWhiteSpace line then
                    None
                else
                    try
                        use document = JsonDocument.Parse line
                        let root = document.RootElement

                        if root.GetProperty("path").GetString() = expectedPath then
                            match root.TryGetProperty "editorVersion" with
                            | true, value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
                            | _ -> None
                        else
                            None
                    with _ ->
                        None)
            |> Array.tryHead

    /// A local editor install the probe can read without any real VS Code: a package.json under an
    /// injected Windows root, or a `0755` `code` script on an injected PATH on Unix.
    let private localEditorProbeEnv (scratch: string) : (string * string option) list =
        if OperatingSystem.IsWindows() then
            let root = Path.Combine(scratch, "localappdata")
            let directory = Path.Combine(root, "Programs", "Microsoft VS Code", "resources", "app")
            Directory.CreateDirectory directory |> ignore
            File.WriteAllText(Path.Combine(directory, "package.json"), """{"version":"9.8.7"}""")
            [ ("LOCALAPPDATA", Some root) ]
        else
            let directory = Path.Combine(scratch, "bin")
            Directory.CreateDirectory directory |> ignore
            let script = Path.Combine(directory, "code")
            File.WriteAllText(script, "#!/bin/sh\necho 9.8.7\n")
            File.SetUnixFileMode(
                script,
                UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)
            let inheritedPath = defaultArg (Option.ofObj (Environment.GetEnvironmentVariable "PATH")) ""
            [ ("PATH", Some(directory + string Path.PathSeparator + inheritedPath)) ]

    let private runGoal0004bCases root ghcpExecutable mockExecutable results =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0004b-")

        try
            use client = createClient ()
            client.Timeout <- timeout
            let s1 = File.ReadAllBytes(scenePath root "s1" "request.json")

            recordCase results "Goal 0004b editor version from the mock" (fun () ->
                let capture = Path.Combine(scratch.FullName, "mock-capture")
                let home = Path.Combine(scratch.FullName, "mock-home")
                writeConfig home """{"editorVersionLocalProbe":false}""" false
                let mockPort, mock = startMock root mockExecutable capture []

                withChild mock (fun _ ->
                    let mockUrl = localUrl mockPort
                    let env = ("GHCP_HOME", Some home) :: editorMockEnv mockUrl
                    let port, child = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)

                    withChild child (fun _ ->
                        let chat = post client (localUrl port + "/chat/completions") s1
                        require (chat.Status = 200) (sprintf "S1 returned %d" chat.Status)
                        let exchange = capturedEditorVersion capture "/copilot_internal/v2/token"
                        let chatVersion = capturedEditorVersion capture "/chat/completions"
                        let expected = Some "vscode/1.999.888"
                        require
                            (exchange = expected && chatVersion = expected)
                            (sprintf "exchange %A, chat %A" exchange chatVersion)
                        sprintf "exchange and chat carry %s" (defaultArg chatVersion "?"))))

            recordCase results "Goal 0004b editor version from the local probe" (fun () ->
                let capture = Path.Combine(scratch.FullName, "local-capture")
                let home = Path.Combine(scratch.FullName, "local-home")
                Directory.CreateDirectory home |> ignore
                let env = ("GHCP_HOME", Some home) :: localEditorProbeEnv (Path.Combine(scratch.FullName, "local"))
                let mockPort, mock = startMock root mockExecutable capture []

                withChild mock (fun _ ->
                    let port, child = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)

                    withChild child (fun _ ->
                        let chat = post client (localUrl port + "/chat/completions") s1
                        require (chat.Status = 200) (sprintf "S1 returned %d" chat.Status)
                        let chatVersion = capturedEditorVersion capture "/chat/completions"
                        require (chatVersion = Some "vscode/9.8.7") (sprintf "chat carries %A" chatVersion)
                        sprintf "chat carries %s" (defaultArg chatVersion "?"))))

            recordCase results "Goal 0004b check-usage prints the quota lines" (fun () ->
                let home = Path.Combine(scratch.FullName, "usage-home")
                writeConfig home """{"editorVersionLocalProbe":false}""" false
                let capture = Path.Combine(scratch.FullName, "usage-capture")
                let mockPort, mock = startMock root mockExecutable capture []

                withChild mock (fun _ ->
                    let mockUrl = localUrl mockPort
                    let run =
                        Proc.runCapture
                            root
                            [ "GHCP_HOME", Some home
                              "GHCP_GITHUB_TOKEN", Some "mock-github-token"
                              "GHCP_GITHUB_API_BASE_URL", Some mockUrl
                              "GHCP_GITHUB_BASE_URL", Some mockUrl
                              yield! editorMockEnv mockUrl ]
                            (Some timeout)
                            ghcpExecutable
                            [ "check-usage" ]

                    let expected =
                        [ "Copilot Usage (plan: individual)"
                          "Quota resets: 2026-02-01"
                          "Quotas:"
                          "  Premium: 3/300 used (1.0% used, 99.0% remaining)"
                          "  Chat: 0/0 used (0.0% used, 100.0% remaining)"
                          "  Completions: 750/1000 used (75.0% used, 25.0% remaining)" ]

                    let missing =
                        expected
                        |> List.filter (fun line -> not (run.Stdout.Contains(line, StringComparison.Ordinal)))

                    require
                        (run.ExitCode = 0 && List.isEmpty missing)
                        (sprintf
                            "exit %d, missing %A, stdout %s"
                            run.ExitCode
                            missing
                            (truncate (Encoding.UTF8.GetBytes run.Stdout)))
                    let usageVersion = capturedEditorVersion capture "/copilot_internal/user"

                    require
                        (usageVersion = Some "vscode/1.999.888")
                        (sprintf "usage carries %A" usageVersion)

                    sprintf
                        "exit %d, %d quota lines, usage carries %s"
                        run.ExitCode
                        expected.Length
                        (defaultArg usageVersion "?")))
        finally
            Directory.Delete(scratch.FullName, recursive = true)

    let private runAuthAndImportCases
        (root: string)
        (ghcpExecutable: string)
        (mockExecutable: string)
        (clients: System.Collections.Generic.List<Proc.ChildProcess>)
        (results: ResizeArray<SmokeCase>)
        : unit =
        let scratchRoot = Path.Combine(Path.GetTempPath(), sprintf "ghcp-smoke-0003-%s" (Guid.NewGuid().ToString("N")))
        let ghcpHome = Path.Combine(scratchRoot, "ghcp-home")
        let authCapture = Path.Combine(scratchRoot, "capture")
        let importSource = Path.Combine(scratchRoot, "ghc-proxy-src")
        let importDest = Path.Combine(scratchRoot, "ghcp-import-dest")
        Directory.CreateDirectory authCapture |> ignore
        Directory.CreateDirectory importSource |> ignore

        try
            let mockPort, mockChild =
                startMock
                    root
                    mockExecutable
                    authCapture
                    [ "--device-script"; "pending,token"; "--device-interval"; "0" ]
            clients.Add mockChild

            let mockUrl = sprintf "http://127.0.0.1:%d" mockPort
            let authEnvStart =
                [ ("GHCP_HOME", Some ghcpHome)
                  ("GHCP_GITHUB_BASE_URL", Some mockUrl)
                  ("GHCP_GITHUB_API_BASE_URL", Some mockUrl)
                  ("GHCP_GITHUB_TOKEN", None)
                  ("GHCP_EDITOR_VERSION_URL", Some "off") ]

            let authRun =
                Proc.runCapture
                    root
                    authEnvStart
                    (Some(TimeSpan.FromSeconds 30.0))
                    ghcpExecutable
                    [ "auth" ]

            let credsPath = Path.Combine(ghcpHome, "credentials.json")
            let credsExists = File.Exists credsPath

            let platformCredsOk, platformDetail =
                if not credsExists then
                    false, "credentials.json missing"
                elif OperatingSystem.IsWindows() then
                    let content = File.ReadAllText credsPath
                    let hasDpapi = content.Contains("dpapi:v1:", StringComparison.Ordinal)
                    hasDpapi, sprintf "dpapi:v1: %b" hasDpapi
                else
                    let dirMode = File.GetUnixFileMode ghcpHome
                    let fileMode = File.GetUnixFileMode credsPath
                    let expectedDir = UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute
                    let expectedFile = UnixFileMode.UserRead ||| UnixFileMode.UserWrite
                    let ok = dirMode = expectedDir && fileMode = expectedFile
                    ok, sprintf "dir=%O file=%O" dirMode fileMode

            results.Add
                { Name = "auth device-flow pending,token"
                  Passed = authRun.ExitCode = 0 && credsExists && platformCredsOk
                  Detail = sprintf "exit %d, %s" authRun.ExitCode platformDetail }

            if authRun.ExitCode = 0 && credsExists then
                let startPort, startChild = startGhcpWithEnv root ghcpExecutable authEnvStart []
                clients.Add startChild

                let client = createClient ()
                try
                    let s1Request = File.ReadAllBytes(scenePath root "s1" "request.json")
                    let s1Expected = File.ReadAllBytes(scenePath root "s1" "response.json")
                    let chatUrl = sprintf "http://127.0.0.1:%d/chat/completions" startPort
                    let controlUrl = sprintf "http://127.0.0.1:%d/__mock/control" mockPort

                    let firstChat = post client chatUrl s1Request
                    results.Add
                        { Name = "start from store chat S1"
                          Passed = firstChat.Status = 200 && bytesEqual firstChat.Body s1Expected
                          Detail = sprintf "status %d, %d bytes" firstChat.Status firstChat.Body.Length }

                    postControl client controlUrl """{"revokeCopilotTokens":true}"""
                    let replayedChat = post client chatUrl s1Request
                    let exchanges = countCapturedPaths authCapture "/copilot_internal/v2/token"

                    results.Add
                        { Name = "revokeCopilotTokens replay S1"
                          Passed = replayedChat.Status = 200 && bytesEqual replayedChat.Body s1Expected && exchanges = 2
                          Detail = sprintf "status %d, exchanges %d" replayedChat.Status exchanges }
                finally
                    client.Dispose()

            let srcCredsPath = Path.Combine(importSource, "credentials.json")
            let srcConfigPath = Path.Combine(importSource, "config.json")
            File.Copy(
                Path.Combine(root, "tests", "Ghcp.CodecTests", "Fixtures", "GitHubTokenStore", "fresh-default.json"),
                srcCredsPath
            )
            File.WriteAllText(srcConfigPath, """{"port":4141}""")
            let credsHashBefore = SHA256.HashData(File.ReadAllBytes srcCredsPath)
            let configHashBefore = SHA256.HashData(File.ReadAllBytes srcConfigPath)

            let importRun =
                Proc.runCapture
                    root
                    [ ("GHCP_HOME", Some importDest); ("GHCP_EDITOR_VERSION_URL", Some "off") ]
                    (Some(TimeSpan.FromSeconds 30.0))
                    ghcpExecutable
                    [ "import-ghc-proxy"; "--from"; importSource ]

            let credsHashAfter = SHA256.HashData(File.ReadAllBytes srcCredsPath)
            let configHashAfter = SHA256.HashData(File.ReadAllBytes srcConfigPath)
            let hashesUnchanged = bytesEqual credsHashBefore credsHashAfter && bytesEqual configHashBefore configHashAfter
            let importedCredsExists = File.Exists(Path.Combine(importDest, "credentials.json"))
            let importedConfigExists = File.Exists(Path.Combine(importDest, "config.json"))

            results.Add
                { Name = "import-ghc-proxy fixture"
                  Passed = importRun.ExitCode = 0 && hashesUnchanged && importedCredsExists && importedConfigExists
                  Detail = sprintf "exit %d, sourceUnchanged=%b" importRun.ExitCode hashesUnchanged }
        finally
            try
                if Directory.Exists scratchRoot then
                    Directory.Delete(scratchRoot, recursive = true)
            with _ ->
                ()

    let private runChatCases (root: string) (client: HttpClient) (ghcpPort: int) (results: ResizeArray<SmokeCase>) : unit =
        for path in [ "/chat/completions"; "/v1/chat/completions" ] do
            let s1Request = File.ReadAllBytes(scenePath root "s1" "request.json")
            let s1Expected = File.ReadAllBytes(scenePath root "s1" "response.json")

            let s1 = post client (sprintf "http://127.0.0.1:%d%s" ghcpPort path) s1Request

            results.Add
                { Name = "chat-non-stream " + path
                  Passed = s1.Status = 200 && bytesEqual s1.Body s1Expected && s1.MediaType = "application/json"
                  Detail = sprintf "status %d, %d bytes" s1.Status s1.Body.Length }

            let s2Request = File.ReadAllBytes(scenePath root "s2" "request.json")
            let s2Expected = File.ReadAllBytes(scenePath root "s2" "response.sse")

            let s2 = post client (sprintf "http://127.0.0.1:%d%s" ghcpPort path) s2Request
            let doneReceived = endsWithDone s2.Body

            results.Add
                { Name = "chat-stream " + path
                  Passed = s2.Status = 200 && bytesEqual s2.Body s2Expected && s2.MediaType = "text/event-stream" && doneReceived
                  Detail = sprintf "status %d, %d bytes, [DONE] %b" s2.Status s2.Body.Length doneReceived }

    let run (root: string) (rid: string) (reusePublished: bool) : SmokeCase list =
        let projects = [ "src/Ghcp/Ghcp.csproj"; "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj" ]

        let artifacts =
            if reusePublished then
                Publish.reusableArtifacts root rid projects
            else
                Publish.publishProjects root rid projects
        let ghcp = artifacts |> List.find (fun artifact -> artifact.Project = "src/Ghcp/Ghcp.csproj")
        let mock = artifacts |> List.find (fun artifact -> artifact.Project = "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj")
        let results = ResizeArray<SmokeCase>()
        let clients = new System.Collections.Generic.List<Proc.ChildProcess>()
        let captureDirectory = Path.Combine(root, "artifacts", "mock-captures")

        if Directory.Exists captureDirectory then
            Directory.Delete(captureDirectory, recursive = true)

        Directory.CreateDirectory captureDirectory |> ignore

        try
            let stageClient = createClient ()

            try
                let mockPort, mockChild = startMock root mock.Executable captureDirectory []
                clients.Add mockChild
                let ghcpPort, ghcpChild = startGhcp root ghcp.Executable mockPort
                clients.Add ghcpChild

                runChatCases root stageClient ghcpPort results

                let controlUrl = sprintf "http://127.0.0.1:%d/__mock/control" mockPort
                let s1Request = File.ReadAllBytes(scenePath root "s1" "request.json")

                for status in [ 500; 429 ] do
                    postControl stageClient controlUrl (sprintf """{"errorStatus":%d}""" status)
                    let response = post stageClient (sprintf "http://127.0.0.1:%d/chat/completions" ghcpPort) s1Request

                    results.Add
                        { Name = sprintf "upstream-%d passthrough" status
                          Passed = response.Status = status && bytesEqual response.Body mockErrorBody
                          Detail = sprintf "status %d, body %s" response.Status (truncate response.Body) }

                postControl stageClient controlUrl """{"errorStatus":null}"""
            finally
                stageClient.Dispose()

            // Catalog loading now needs a live upstream during startup.
            let refusedGhcpPort, refusedGhcp =
                let refusedMockPort, refusedMock = startMock root mock.Executable captureDirectory []
                withChild refusedMock (fun _ -> startGhcp root ghcp.Executable refusedMockPort)
            clients.Add refusedGhcp

            let refusedClient = createClient ()

            try
                let response =
                    post refusedClient (sprintf "http://127.0.0.1:%d/chat/completions" refusedGhcpPort) (File.ReadAllBytes(scenePath root "s1" "request.json"))

                let errorType =
                    try
                        use document = JsonDocument.Parse(response.Body)
                        document.RootElement.GetProperty("error").GetProperty("type").GetString()
                    with _ ->
                        ""

                results.Add
                    { Name = "refused-upstream 500 error"
                      Passed = response.Status = 500 && errorType = "error"
                      Detail =
                        sprintf
                            "status %d, type %s"
                            response.Status
                            (defaultArg (Option.ofObj errorType) "") }
            finally
                refusedClient.Dispose()

            let rejectingMockPort, rejectingMock =
                startMock root mock.Executable captureDirectory [ "--token-status"; "401" ]
            clients.Add rejectingMock
            let secret = "ghp_smoke_secret_0001"

            let rejected =
                Proc.runCapture
                    root
                    editorOffEnv
                    (Some(TimeSpan.FromSeconds 30.0))
                    ghcp.Executable
                    [ "start"
                      "--port"
                      string (Proc.findFreePort ())
                      "--github-token"
                      secret
                      "--github-api-base-url"
                      sprintf "http://127.0.0.1:%d" rejectingMockPort ]

            let output = Output.combined rejected.Stdout rejected.Stderr

            results.Add
                { Name = "rejected-token-exchange exit"
                  Passed = rejected.ExitCode <> 0 && not (output.Contains(secret, StringComparison.Ordinal))
                  Detail = sprintf "exit %d, token leaked %b, output %s" rejected.ExitCode (output.Contains(secret, StringComparison.Ordinal)) (truncate (Encoding.UTF8.GetBytes output)) }

            let exposed =
                Proc.runCapture
                    root
                    editorOffEnv
                    (Some(TimeSpan.FromSeconds 30.0))
                    ghcp.Executable
                    [ "start"
                      "--port"
                      string (Proc.findFreePort ())
                      "--host"
                      "0.0.0.0"
                      "--github-token"
                      secret
                      "--github-api-base-url"
                      sprintf "http://127.0.0.1:%d" rejectingMockPort ]

            let warningOnStderr =
                exposed.Stderr.Contains("warning", StringComparison.Ordinal)
                && exposed.Stderr.Contains("0.0.0.0", StringComparison.Ordinal)

            results.Add
                { Name = "non-loopback bind warning"
                  Passed = exposed.ExitCode <> 0 && warningOnStderr
                  Detail = sprintf "exit %d, stderr %s" exposed.ExitCode (truncate (Encoding.UTF8.GetBytes exposed.Stderr)) }

            runAuthAndImportCases root ghcp.Executable mock.Executable clients results
            runGoal0004Cases root ghcp.Executable mock.Executable results
            runGoal0004bCases root ghcp.Executable mock.Executable results

            List.ofSeq results
        finally
            for child in clients do
                Proc.stopChild child
