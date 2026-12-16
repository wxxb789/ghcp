namespace Ghcp.Harness

module Smoke =

    open System
    open System.IO
    open System.Net
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json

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

    let private createClient () : HttpClient =
        let handler = new SocketsHttpHandler()
        handler.UseProxy <- false
        handler.AutomaticDecompression <- DecompressionMethods.All
        let client = new HttpClient(handler, disposeHandler = true)
        client.Timeout <- TimeSpan.FromMinutes 5.0
        client

    let private post (client: HttpClient) (url: string) (body: byte[]) : HttpResult =
        use content = new ByteArrayContent(body)
        content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
        use request = new HttpRequestMessage(HttpMethod.Post, url)
        request.Content <- content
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
        port, Proc.startReady root "mock" [ ("GHCP_MOCK_CAPTURE_DIR", captureDirectory) ] executable arguments port

    let private startGhcpWithEnv
        (root: string)
        (executable: string)
        (env: (string * string) list)
        (arguments: string list)
        : int * Proc.ChildProcess =
        let port = Proc.findFreePort ()
        let allArgs = [ "start"; "--port"; string port ] @ arguments
        port, Proc.startReady root "ghcp" env executable allArgs port

    let private startGhcp (root: string) (executable: string) (mockPort: int) : int * Proc.ChildProcess =
        startGhcpWithEnv
            root
            executable
            []
            [ "--github-token"
              "mock-github-token"
              "--github-api-base-url"
              sprintf "http://127.0.0.1:%d" mockPort ]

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
                [ ("GHCP_HOME", ghcpHome)
                  ("GHCP_GITHUB_BASE_URL", mockUrl)
                  ("GHCP_GITHUB_API_BASE_URL", mockUrl) ]

            let authEnvCapture =
                authEnvStart |> List.map (fun (k, v) -> k, Some v)

            let authRun =
                Proc.runCapture
                    root
                    authEnvCapture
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
            File.WriteAllText(
                srcCredsPath,
                "{\n  \"version\": 1,\n  \"activeAccount\": \"default\",\n  \"accounts\": {\n    \"default\": {\n      \"githubToken\": \"Z2h1X0ZBS0VfMDAwMQ==\"\n    }\n  }\n}\n"
            )
            File.WriteAllText(srcConfigPath, """{"port":4141}""")
            let credsHashBefore = SHA256.HashData(File.ReadAllBytes srcCredsPath)
            let configHashBefore = SHA256.HashData(File.ReadAllBytes srcConfigPath)

            let importRun =
                Proc.runCapture
                    root
                    [ ("GHCP_HOME", Some importDest) ]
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
            let endsWithDone = s2.Body.Length >= streamDone.Length && bytesEqual (s2.Body.[s2.Body.Length - streamDone.Length ..]) streamDone

            results.Add
                { Name = "chat-stream " + path
                  Passed = s2.Status = 200 && bytesEqual s2.Body s2Expected && s2.MediaType = "text/event-stream" && endsWithDone
                  Detail = sprintf "status %d, %d bytes, [DONE] %b" s2.Status s2.Body.Length endsWithDone }

    let private runM365Cases root (rid: string) executable (results: ResizeArray<SmokeCase>) =
        let invoke args = Proc.runCapture root [] (Some(TimeSpan.FromSeconds 15.0)) executable args
        let add name passed detail = results.Add { Name = name; Passed = passed; Detail = detail }
        let duplicate = invoke [ "m365"; "status"; "--auth-backends"; "winrt,winrt" ]
        add "m365 duplicate backend" (duplicate.ExitCode = 2 && duplicate.Stderr.Contains("duplicate backend 'winrt'", StringComparison.Ordinal))
            (sprintf "exit %d, %s" duplicate.ExitCode (duplicate.Stderr.Trim()))

        let unknown = invoke [ "start"; "--msc-auth-exe"; "x" ]
        let normalUnknown = invoke [ "start"; "--unknown-x" ]
        add "m365 removed helper flag"
            (unknown.ExitCode = normalUnknown.ExitCode && unknown.ExitCode <> 0 && unknown.Stderr.Contains("--msc-auth-exe", StringComparison.Ordinal))
            (sprintf "exit %d, normal unknown-option exit %d" unknown.ExitCode normalUnknown.ExitCode)

        let status = invoke [ "m365"; "status"; "--json" ]
        let windows = rid.StartsWith("win-", StringComparison.Ordinal)
        let unsupported = "M365 requires the Windows token broker"
        let statusPassed =
            if status.ExitCode <> 0 then false
            else
                try
                    use document = JsonDocument.Parse status.Stdout
                    let entries = document.RootElement.EnumerateArray() |> Seq.toArray
                    let backend (entry: JsonElement) = entry.GetProperty("backend").GetString()
                    let availability (entry: JsonElement) = entry.GetProperty("availability").GetString()
                    let cause (entry: JsonElement) = entry.GetProperty("cause").GetString()
                    entries.Length = 2 && backend entries.[0] = "winrt" && backend entries.[1] = "msal"
                    && availability entries.[1] = "Unavailable"
                    && (if windows then
                            cause entries.[1] = "msal backend not built (Goal 0019a)"
                            && (availability entries.[0] = "Ready"
                                || (availability entries.[0] = "Unavailable" && not (String.IsNullOrEmpty(cause entries.[0]))))
                        else availability entries.[0] = "Unavailable" && (entries |> Array.forall (fun entry -> cause entry = unsupported)))
                with
                | :? JsonException | :? InvalidOperationException | :? Collections.Generic.KeyNotFoundException -> false
        add "m365 backend status" statusPassed (sprintf "exit %d, %s" status.ExitCode (status.Stdout.Trim()))

        if not windows then
            let token = invoke [ "m365"; "token" ]
            add "m365 token unavailable off Windows"
                (token.ExitCode = 1 && token.Stderr.Contains("Unavailable (class 3)", StringComparison.Ordinal))
                (sprintf "exit %d, %s" token.ExitCode (token.Stderr.Trim()))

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
        runM365Cases root rid ghcp.Executable results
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

            let closedPort = Proc.findFreePort ()
            let refusedMockPort, refusedMock =
                startMock root mock.Executable captureDirectory [ "--api-base"; sprintf "http://127.0.0.1:%d" closedPort ]
            clients.Add refusedMock
            let refusedGhcpPort, refusedGhcp = startGhcp root ghcp.Executable refusedMockPort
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
                    []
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
                    []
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

            List.ofSeq results
        finally
            for child in clients do
                Proc.stopChild child
