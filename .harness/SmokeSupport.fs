namespace Ghcp.Harness

module SmokeSupport =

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

    type HttpResult =
        { Status: int
          Body: byte[]
          MediaType: string }

    let mockErrorBody : byte[] =
        Encoding.UTF8.GetBytes("""{"error":{"message":"mock upstream error","type":"upstream_error"}}""")

    let streamDone : byte[] = Encoding.UTF8.GetBytes("data: [DONE]\n\n")
    let timeout = TimeSpan.FromSeconds 30.0
    let clearedProxyEnv =
        [ "http_proxy", None; "HTTP_PROXY", None; "https_proxy", None; "HTTPS_PROXY", None
          "all_proxy", None; "ALL_PROXY", None; "no_proxy", None; "NO_PROXY", None ]

    // Every ghcp process runs with the editor-version probe pointed at a loopback value, never the
    // default AUR URL: `off` unless the case probes the mock.
    let editorOffEnv = [ ("GHCP_EDITOR_VERSION_URL", Some "off") ]

    let editorMockEnv (mockUrl: string) =
        [ ("GHCP_EDITOR_VERSION_URL", Some(mockUrl + "/__mock/editor-version")) ]

    let createClient () : HttpClient =
        let handler = new SocketsHttpHandler()
        handler.UseProxy <- false
        handler.AutomaticDecompression <- DecompressionMethods.All
        let client = new HttpClient(handler, disposeHandler = true)
        client.Timeout <- TimeSpan.FromMinutes 5.0
        client

    let jsonPost (url: string) (body: byte[]) =
        let request = new HttpRequestMessage(HttpMethod.Post, url)
        let content = new ByteArrayContent(body)
        content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
        request.Content <- content
        request

    let post (client: HttpClient) (url: string) (body: byte[]) : HttpResult =
        use request = jsonPost url body
        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()

        { Status = int response.StatusCode
          Body = bytes
          MediaType =
            match response.Content.Headers.ContentType with
            | null -> ""
            | contentType -> defaultArg (Option.ofObj contentType.MediaType) "" }

    let postControl (client: HttpClient) (url: string) (json: string) : unit =
        let result = post client url (Encoding.UTF8.GetBytes json)

        if result.Status <> 204 then
            failwithf "mock control endpoint returned %d" result.Status

    let truncate (bytes: byte[]) : string =
        let text = Encoding.UTF8.GetString(bytes)

        if text.Length <= 160 then
            text
        else
            text.Substring(0, 160) + "..."

    let formatJson (cases: SmokeCase list) : string =
        use stream = new MemoryStream()
        use writer = new Utf8JsonWriter(stream)
        writer.WriteStartObject()
        writer.WriteNumber("schema_version", 1)
        writer.WriteString("rid", Host.hostRuntimeIdentifier ())
        writer.WriteBoolean("ok", cases |> List.forall (fun case -> case.Passed))
        writer.WriteStartArray("checks")

        for case in cases do
            writer.WriteStartObject()
            writer.WriteString("name", case.Name)
            writer.WriteString("status", if case.Passed then "pass" else "fail")
            writer.WriteString("detail", case.Detail)
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        Encoding.UTF8.GetString(stream.ToArray())

    let bytesEqual (left: byte[]) (right: byte[]) : bool = left.AsSpan().SequenceEqual right

    let endsWithDone (body: byte[]) = body.AsSpan().EndsWith(streamDone.AsSpan())

    let localUrl port = sprintf "http://127.0.0.1:%d" port

    let mockStartArgs mockPort =
        [ "--github-token"; "mock-github-token"
          "--github-api-base-url"; localUrl mockPort
          "--github-base-url"; localUrl mockPort ]

    let ghcpArguments port arguments = [ "start"; "--port"; string port ] @ arguments

    let scenePath (root: string) (scenario: string) (fileName: string) : string =
        Path.Combine(root, "bench", "scenarios", scenario, fileName)

    let startMock
        (root: string)
        (executable: string)
        (captureDirectory: string)
        (extraArguments: string list)
        : int * Proc.ChildProcess =
        let port = Proc.findFreePort ()
        let arguments = [ "--port"; string port; "--scenarios"; Path.Combine(root, "bench", "scenarios") ] @ extraArguments
        let child =
            Proc.startReady root "mock" [ ("GHCP_MOCK_CAPTURE_DIR", Some captureDirectory) ]
                (Proc.publishedExecutable root executable) arguments port

        let portArgument flag =
            arguments
            |> List.tryFindIndex ((=) flag)
            |> Option.bind (fun index -> arguments |> List.tryItem (index + 1))
            |> Option.bind (fun text ->
                match Int32.TryParse text with
                | true, value -> Some value
                | _ -> None)

        let extraPorts = [ portArgument "--tls-port"; portArgument "--connect-proxy" ] |> List.choose id

        for extraPort in extraPorts do
            if not (Proc.waitForTcpUntilStopped "127.0.0.1" extraPort timeout (fun () -> child.Process.HasExited)) then
                let exited = child.Process.HasExited
                let exitCode = if exited then child.Process.ExitCode else 0
                Proc.stopChild child
                let status = if exited then sprintf " (exited %d)" exitCode else ""
                failwithf "mock port %d did not become ready%s (log %s)" extraPort status child.LogPath

        port, child

    let startGhcpWithEnv
        (root: string)
        (executable: string)
        (env: (string * string option) list)
        (arguments: string list)
        : int * Proc.ChildProcess =
        let port = Proc.findFreePort ()
        port, Proc.startReady root "ghcp" (editorOffEnv @ env)
            (Proc.publishedExecutable root executable) (ghcpArguments port arguments) port

    let startGhcp (root: string) (executable: string) (mockPort: int) : int * Proc.ChildProcess =
        startGhcpWithEnv root executable [] (mockStartArgs mockPort)

    let capturedRequests (captureDirectory: string) : JsonElement array =
        if not (Directory.Exists captureDirectory) then
            [||]
        else
            Directory.GetFiles(captureDirectory, "requests-*.jsonl")
            |> Array.collect File.ReadAllLines
            |> Array.choose (fun line ->
                if String.IsNullOrWhiteSpace line then
                    None
                else
                    try
                        use doc = JsonDocument.Parse line
                        Some (doc.RootElement.Clone())
                    with _ ->
                        None)

    let countCapturedPaths (captureDirectory: string) (expectedPath: string) : int =
        capturedRequests captureDirectory
        |> Array.filter (fun request -> request.GetProperty("path").GetString() = expectedPath)
        |> Array.length

    let require condition detail = if not condition then failwith detail

    let waitUntil (clock: Stopwatch) (predicate: unit -> bool) =
        let mutable ready = predicate ()
        while not ready && clock.Elapsed < timeout do
            Task.Delay(20).GetAwaiter().GetResult()
            ready <- predicate ()

        ready && clock.Elapsed < timeout

    let recordCase (results: ResizeArray<SmokeCase>) name action =
        let passed, detail =
            try true, action ()
            with ex -> false, ex.Message

        results.Add { Name = name; Passed = passed; Detail = detail }

    /// Names and details of the failed cases, for the check detail so a failing run is actionable even
    /// when lines are truncated.
    let failedCaseDetail (cases: SmokeCase list) : string =
        cases
        |> List.filter (fun case -> not case.Passed)
        |> List.map (fun case -> sprintf "%s (%s)" case.Name case.Detail)
        |> String.concat "; "

    let withChild (child: Proc.ChildProcess) action =
        try action child
        finally Proc.stopChild child

    let withObservedGhcp root executable env arguments newGroup action =
        let port = Proc.findFreePort ()
        let stdout, stderr = ConcurrentQueue<string>(), ConcurrentQueue<string>()
        let observe isStdout line = (if isStdout then stdout else stderr).Enqueue line
        let child =
            Proc.startBackgroundObserved root "ghcp" (editorOffEnv @ env)
                (Proc.publishedExecutable root executable) (ghcpArguments port arguments) newGroup observe

        withChild child (fun child -> action port child stdout stderr)

    let withObservedGhcpStdin root executable env arguments payload action =
        let port = Proc.findFreePort ()
        let stdout, stderr = ConcurrentQueue<string>(), ConcurrentQueue<string>()
        let observe isStdout line = (if isStdout then stdout else stderr).Enqueue line
        let child =
            Proc.startBackgroundWithStdin root "ghcp" (editorOffEnv @ env)
                (Proc.publishedExecutable root executable) (ghcpArguments port arguments) payload observe
        withChild child (fun child ->
            require (Proc.waitForTcpUntilStopped "127.0.0.1" port timeout (fun () -> child.Process.HasExited))
                (sprintf "ghcp did not listen on port %d (log %s)" port child.LogPath)
            action port child stdout stderr)

    let writeConfig home (json: string) bom =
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

    let get (client: HttpClient) url =
        use response = client.GetAsync(url: string).GetAwaiter().GetResult()
        require (response.StatusCode = HttpStatusCode.OK) (sprintf "GET %s returned %d" url (int response.StatusCode))
        response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult(), string response.Content.Headers.ContentType

    let checkOperatorRoutes (client: HttpClient) proxyUrl mockUrl =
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
                 && ids =
                    [| "claude-opus-5.5"; "claude-sonnet-5"; "claude-sonnet-4.5"; "claude-haiku-4.5"
                       "gpt-4.1"; "grok-4.5"; "mock-responses-only"; "mock-chat-responses" |]
                 && entries.[0].GetProperty("owned_by").GetString() = "Anthropic"
                 && not (fst (entries.[1].TryGetProperty("owned_by")))
                 && entries.[2].GetProperty("owned_by").ValueKind = JsonValueKind.Null
                 && entries.[3].GetProperty("owned_by").GetString() = "Anthropic") ("unexpected models list: " + truncate modelsBody)

        get client (proxyUrl + "/token") |> ignore
        let usage, usageType = get client (proxyUrl + "/usage")
        let upstreamUsage, _ = get client (mockUrl + "/copilot_internal/user")
        require (usageType = "application/json; charset=utf-8" && bytesEqual usage upstreamUsage
                 && (Encoding.UTF8.GetString usage).Contains("\"overage_count\":1.0", StringComparison.Ordinal)) "usage did not preserve the mock bytes and content type"
        version

    let awaitBanner (child: Proc.ChildProcess) (stdout: ConcurrentQueue<string>) (stderr: ConcurrentQueue<string>) =
        let complete () =
            stdout.ToArray() |> Array.exists (fun line -> line.StartsWith("    claude-haiku-*", StringComparison.Ordinal))

        let printed = waitUntil (Stopwatch.StartNew()) (fun () -> complete () || child.Process.HasExited)

        let tail (queue: ConcurrentQueue<string>) =
            String.Join(" | ", queue.ToArray() |> Array.rev |> Array.truncate 6 |> Array.rev)

        require (printed && complete () && not child.Process.HasExited)
            (sprintf "no startup banner (log %s; exited %b; stdout %d: %s; stderr %d: %s)"
                child.LogPath child.Process.HasExited stdout.Count (tail stdout) stderr.Count (tail stderr))

    let checkBanner (client: HttpClient) mockUrl port (child: Proc.ChildProcess)
                    (stdout: ConcurrentQueue<string>) (stderr: ConcurrentQueue<string>) =
        awaitBanner child stdout stderr

        use tcp = new TcpClient()
        use connectTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds 250.0)
        tcp.ConnectAsync(IPAddress.Loopback, port, connectTimeout.Token).AsTask().GetAwaiter().GetResult()

        let proxyUrl = localUrl port
        let version = checkOperatorRoutes client proxyUrl mockUrl
        let banner =
            [| "ghcp v" + version; ""
               "  Account     default"; "  Endpoint    " + mockUrl; "  Dashboard   " + localUrl port + "/dashboard"; "  Local Proxy " + proxyUrl; ""
               "  Fallbacks"; "    claude-opus-*    -> claude-opus-5.5"
               "    claude-sonnet-*  -> claude-sonnet-5"; "    claude-haiku-*   -> claude-haiku-4.5" |]

        let printedBanner = stdout.ToArray() |> Array.take banner.Length
        require (printedBanner = banner) ("unexpected stdout banner: " + String.Join(" | ", printedBanner))
        let warnings = stderr.ToArray() |> Array.filter (fun line -> line.Contains("ghcp: warning:", StringComparison.Ordinal))
        require (warnings.Length = 2 && warnings.[0].Contains("invalid fields", StringComparison.Ordinal)
                 && warnings.[0].Contains("compactUseSmallModel", StringComparison.Ordinal)
                 && not (warnings.[0].Contains("unknown fields", StringComparison.Ordinal))
                 && warnings.[1] = "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active.")
            ("unexpected stderr warnings: " + String.Join(" | ", warnings))

        sprintf "config and migration warnings, operator routes OK, TCP connected after banner: %s" (String.Join(" | ", banner |> Array.filter ((<>) "")))

    let checkDrain root executable args env (client: HttpClient) mockUrl capture signal =
        Proc.withSignalConsole (fun () ->
            let newGroup = signal = Proc.CtrlBreak
            withObservedGhcp root executable env args newGroup (fun port child stdout stderr ->
                awaitBanner child stdout stderr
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
