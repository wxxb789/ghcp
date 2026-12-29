namespace Ghcp.Harness

module Smoke =

    open System
    open System.Collections.Concurrent
    open System.Collections.Generic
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
    open SmokeSupport

    let private runGoal0004Cases root ghcpExecutable mockExecutable results =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0004-")
        let env home = [ "GHCP_HOME", Some home; "GHCP_EDITOR_VERSION_URL", Some "off"; "GHCP_USE_ENV_PROXY", None; "NO_COLOR", Some "1"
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
                    [ ("accountRouting", """{"accountRouting":42}""", "accountRouting is invalid") ]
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
                            defaultEnv @ clearedProxyEnv @ [ "GHCP_USE_ENV_PROXY", Some "1"
                                                             "HTTP_PROXY", Some(localUrl proxyPort); "NO_PROXY", bypass ]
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

    let private runGoal0004cCases root ghcpExecutable mockExecutable results =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0004c-")
        let home name = Path.Combine(scratch.FullName, name)
        let secret = "mock-github-token"
        let args url = [ "--github-token"; secret; "--github-api-base-url"; url; "--github-base-url"; url; "--verbose" ]
        let env name =
            [ "GHCP_HOME", Some(home name); "GHCP_EDITOR_VERSION_URL", Some "off"
              "GHCP_EXTRA_CA_CERTS", None; "GHCP_USE_ENV_PROXY", None ]
            @ clearedProxyEnv
        let request = File.ReadAllBytes(scenePath root "s1" "request.json")
        let expected = File.ReadAllBytes(scenePath root "s1" "response.json")
        use client = createClient ()
        client.Timeout <- timeout
        let checkS1 port =
            let response = post client (localUrl port + "/chat/completions") request
            require (response.Status = 200 && bytesEqual response.Body expected) (sprintf "S1 status %d or body mismatch" response.Status)

        try
            recordCase results "Goal 0004c extra CA" (fun () ->
                let tlsPort = Proc.findFreePort ()
                let tlsUrl = sprintf "https://127.0.0.1:%d" tlsPort
                let tlsDir = home "tls"
                let _, mock = startMock root mockExecutable (home "tls-capture") [ "--tls-port"; string tlsPort; "--tls-dir"; tlsDir ]
                withChild mock (fun _ ->
                    let withCa ca = "GHCP_EXTRA_CA_CERTS", ca |> Option.map (fun name -> Path.Combine(tlsDir, name))
                    let port, ghcp = startGhcpWithEnv root ghcpExecutable (env "trusted" @ [ withCa (Some "ca-a.pem") ]) (args tlsUrl)
                    withChild ghcp (fun _ -> checkS1 port)
                    for name, bundle in [ "unset", None; "unrelated", Some "ca-b.pem" ] do
                        let run = Proc.runCapture root (env name @ [ withCa bundle ]) (Some timeout)
                                      ghcpExecutable (ghcpArguments (Proc.findFreePort ()) (args tlsUrl))
                        let output = Output.combined run.Stdout run.Stderr
                        require (run.ExitCode = 1 && run.Stderr.Contains("TLS validation failed", StringComparison.Ordinal)
                                 && not (output.Contains("-----BEGIN") || output.Contains secret))
                            (sprintf "%s CA: exit %d, expected safe TLS validation failure" name run.ExitCode)
                    "trusted S1 200 (exact body); unset exit 1; unrelated exit 1"))

            recordCase results "Goal 0004c SOCKS5" (fun () ->
                let proxyLog = home "proxy.jsonl"
                let proxyPort = Proc.findFreePort ()
                let mockPort, mock =
                    startMock root mockExecutable (home "socks-capture")
                        [ "--connect-proxy"; string proxyPort; "--proxy-log"; proxyLog; "--socks-require-auth"; "u:p" ]
                withChild mock (fun _ ->
                    let environment = env "socks" @ [ "GHCP_USE_ENV_PROXY", Some "1"
                                                      "ALL_PROXY", Some(sprintf "socks5://u:p@127.0.0.1:%d" proxyPort) ]
                    let port, logPath =
                        withObservedGhcp root ghcpExecutable environment (args (localUrl mockPort)) false (fun port child _ _ ->
                            require
                                (Proc.waitForTcpUntilStopped "127.0.0.1" port timeout (fun () -> child.Process.HasExited))
                                (sprintf "SOCKS5 ghcp did not start (log %s)" child.LogPath)
                            checkS1 port
                            port, child.LogPath)
                    let output = File.ReadAllText logPath
                    require (not (output.Contains("u:p") || output.Contains("dTpw") || output.Contains secret)) "secret leaked to console"
                    let authority = sprintf "127.0.0.1:%d" mockPort
                    let line = File.ReadAllLines proxyLog |> Array.tryFind (fun line ->
                        use doc = JsonDocument.Parse line
                        let entry = doc.RootElement
                        entry.GetProperty("method").GetString() = "SOCKS5"
                        && entry.GetProperty("authority").GetString() = authority
                        && entry.GetProperty("socksUser").GetString() = "u")
                    require line.IsSome "SOCKS5 log did not record authenticated traffic to the mock"
                    sprintf "S1 200 (exact body) via port %d; %s" port line.Value))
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
                  yield! editorOffEnv ]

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
                    (editorOffEnv @ [ ("GHCP_HOME", Some importDest) ])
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

    let private runChatCases (root: string) (client: HttpClient) (ghcpPort: int) (captureDirectory: string) (results: ResizeArray<SmokeCase>) : unit =
        for path in [ "/chat/completions"; "/v1/chat/completions" ] do
            let s1Request = File.ReadAllBytes(scenePath root "s1" "request.json")
            let s1Expected = File.ReadAllBytes(scenePath root "s1" "response.json")

            let s1 = post client (sprintf "http://127.0.0.1:%d%s" ghcpPort path) s1Request

            results.Add
                { Name = "chat-non-stream " + path
                  Passed = s1.Status = 200 && bytesEqual s1.Body s1Expected && s1.MediaType = "application/json"
                  Detail = sprintf "status %d, %d bytes" s1.Status s1.Body.Length }

            let upstreamResult = SmokeChat.s1UpstreamShape root captureDirectory

            results.Add
                { Name = "S1 upstream shape " + path
                  Passed = fst upstreamResult
                  Detail = snd upstreamResult }

            let s2Request = File.ReadAllBytes(scenePath root "s2" "request.json")
            let s2Expected = File.ReadAllBytes(scenePath root "s2" "response.sse")

            let s2 = post client (sprintf "http://127.0.0.1:%d%s" ghcpPort path) s2Request
            let doneReceived = endsWithDone s2.Body

            results.Add
                { Name = "chat-stream " + path
                  Passed = s2.Status = 200 && bytesEqual s2.Body s2Expected && s2.MediaType = "text/event-stream" && doneReceived
                  Detail = sprintf "status %d, %d bytes, [DONE] %b" s2.Status s2.Body.Length doneReceived }

    let private runM365Cases root (rid: string) executable (results: ResizeArray<SmokeCase>) =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-m365-")
        let home = Path.Combine(scratch.FullName, "home")
        let env = editorOffEnv @ [ ("GHCP_HOME", Some home) ]
        let invoke args = Proc.runCapture root env (Some(TimeSpan.FromSeconds 15.0)) executable args
        let add name passed detail = results.Add { Name = name; Passed = passed; Detail = detail }
        try
            Directory.CreateDirectory home |> ignore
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
                        let installKind (entry: JsonElement) =
                            entry.GetProperty("installState").GetProperty("kind").GetString()
                        entries.Length = 2 && backend entries.[0] = "winrt" && backend entries.[1] = "msal"
                        && (if windows then
                                availability entries.[1] = "Installable"
                                && installKind entries.[1] = "NotInstalled"
                                && not (Directory.Exists(Path.Combine(home, "native")))
                                && (availability entries.[0] = "Ready"
                                    || (availability entries.[0] = "Unavailable" && not (String.IsNullOrEmpty(cause entries.[0]))))
                            else availability entries.[0] = "Unavailable" && availability entries.[1] = "Unavailable"
                                 && (entries |> Array.forall (fun entry -> cause entry = unsupported)))
                    with
                    | :? JsonException | :? InvalidOperationException | :? Collections.Generic.KeyNotFoundException -> false
            add "m365 backend status" statusPassed (sprintf "exit %d, %s" status.ExitCode (status.Stdout.Trim()))

            if not windows then
                let token = invoke [ "m365"; "token" ]
                add "m365 token unavailable off Windows"
                    (token.ExitCode = 1 && token.Stderr.Contains("Unavailable (class 3)", StringComparison.Ordinal))
                    (sprintf "exit %d, %s" token.ExitCode (token.Stderr.Trim()))
                let install = invoke [ "m365"; "install"; "--json" ]
                let installPassed =
                    install.ExitCode = 1
                    && (try
                            use document = JsonDocument.Parse install.Stdout
                            document.RootElement.GetProperty("class").GetString() = "Unavailable"
                            && document.RootElement.GetProperty("cause").GetString() = unsupported
                        with
                        | :? JsonException | :? InvalidOperationException | :? Collections.Generic.KeyNotFoundException -> false)
                add "m365 install unavailable off Windows" installPassed
                    (sprintf "exit %d, %s" install.ExitCode install.Stdout)
        finally
            Directory.Delete(scratch.FullName, recursive = true)

    let run (root: string) (rid: string) (reusePublished: bool) (captureDirectory: string) (requireUi: bool) : SmokeCase list =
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

                runChatCases root stageClient ghcpPort captureDirectory results
                SmokeChat.runMessagesCases
                    root
                    stageClient
                    ghcpPort
                    captureDirectory
                    (fun name passed detail -> results.Add { Name = name; Passed = passed; Detail = detail })
                SmokeChat.runResponsesCases
                    root
                    stageClient
                    ghcpPort
                    captureDirectory
                    (fun name passed detail -> results.Add { Name = name; Passed = passed; Detail = detail })
                SmokeChat.runCrossWireCases
                    root
                    stageClient
                    ghcpPort
                    captureDirectory
                    (fun name passed detail -> results.Add { Name = name; Passed = passed; Detail = detail })

                let bridgeHome = Directory.CreateTempSubdirectory("ghcp-smoke-0010a-")

                try
                    writeConfig bridgeHome.FullName """{"responsesChatCompletionsFallback":true}""" false
                    let bridgePort, bridgeChild =
                        startGhcpWithEnv
                            root
                            ghcp.Executable
                            [ ("GHCP_HOME", Some bridgeHome.FullName) ]
                            (mockStartArgs mockPort)

                    withChild bridgeChild (fun _ ->
                        SmokeChat.runResponsesChatBridgeCase
                            root
                            stageClient
                            bridgePort
                            captureDirectory
                            (fun name passed detail ->
                                results.Add { Name = name; Passed = passed; Detail = detail }))
                finally
                    Directory.Delete(bridgeHome.FullName, recursive = true)

                let controlUrl = sprintf "http://127.0.0.1:%d/__mock/control" mockPort
                let s1Request = File.ReadAllBytes(scenePath root "s1" "request.json")

                postControl stageClient controlUrl """{"errorStatus":500}"""
                let response = post stageClient (sprintf "http://127.0.0.1:%d/chat/completions" ghcpPort) s1Request

                results.Add
                    { Name = "upstream-500 passthrough"
                      Passed = response.Status = 500 && bytesEqual response.Body mockErrorBody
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
            runGoal0004cCases root ghcp.Executable mock.Executable results
            SmokeRecovery.run root ghcp.Executable mock.Executable results
            SmokeAccountRouting.run root ghcp.Executable mock.Executable results
            SmokeAccountRegistry.run root ghcp.Executable mock.Executable results
            SmokeModelRouting.run root ghcp.Executable mock.Executable results
            SmokeRequestPolicy.run root ghcp.Executable mock.Executable results
            SmokeCrossWireFallback.run root ghcp.Executable mock.Executable results
            SmokeObservability.run root ghcp.Executable mock.Executable results
            SmokeDashboardAccounts.run root ghcp.Executable mock.Executable results
            SmokeDashboardRefresh.run root ghcp.Executable mock.Executable results
            if requireUi then SmokeDashboardUi.run root ghcp.Executable mock.Executable results
            SmokeM365.run root rid ghcp.Executable results
            SmokeM365Dashboard.run root ghcp.Executable mock.Executable results
            SmokeEmbeddingsImages.run root ghcp.Executable mock.Executable results
            SmokeDecisions.run root ghcp.Executable mock.Executable results
            SmokeResponsesEmulator.run root ghcp.Executable mock.Executable results
            SmokeCliOps.run root rid ghcp.Executable mock.Executable results
            SmokeCliRelease.run root rid ghcp.Executable mock.Executable results

            List.ofSeq results
        finally
            for child in clients do
                Proc.stopChild child
