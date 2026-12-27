namespace Ghcp.Harness

module SmokeM365 =

    open System
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json
    open SmokeSupport

    let private configCases =
        [ "duplicate", """{"m365":{"authBackends":["winrt","winrt"]}}""", "m365.authBackends contains duplicate backend 'winrt'."
          "unknown", """{"m365":{"authBackends":["bogus"]}}""", "m365.authBackends accepts only winrt and msal, in lowercase and without whitespace."
          "empty", """{"m365":{"authBackends":[]}}""", "m365.authBackends must not be empty"
          "non-array", """{"m365":{"authBackends":"winrt"}}""", "expected an array for m365.authBackends"
          "non-string", """{"m365":{"authBackends":["winrt",42]}}""", "m365.authBackends entries must be strings" ]

    let private errorEnvelope (body: byte[]) : string option * string option =
        try
            use document = JsonDocument.Parse body
            let root = document.RootElement

            let topType =
                match root.TryGetProperty "type" with
                | true, value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
                | _ -> None

            let message =
                match root.TryGetProperty "error" with
                | true, error when error.ValueKind = JsonValueKind.Object ->
                    match error.TryGetProperty "message" with
                    | true, value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
                    | _ -> None
                | _ -> None

            topType, message
        with :? JsonException ->
            None, None

    let private configValidation (root: string) (ghcpExecutable: string) (results: ResizeArray<SmokeCase>) =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0019b-config-")

        try
            recordCase results "Goal 0019b m365 config validation" (fun () ->
                let outcomes =
                    configCases
                    |> List.map (fun (name, json, message) ->
                        let home = Path.Combine(scratch.FullName, name)
                        writeConfig home json false
                        let env =
                            [ "GHCP_HOME", Some home
                              "GHCP_GITHUB_TOKEN", None
                              "GHCP_USE_ENV_PROXY", None
                              "NO_COLOR", Some "1" ]
                            @ editorOffEnv
                            @ clearedProxyEnv
                        let run =
                            Proc.runCapture root env (Some timeout) (Proc.publishedExecutable root ghcpExecutable)
                                [ "start"; "--port"; string (Proc.findFreePort ()); "--upstream"; "m365" ]
                        let expectedLine = "ghcp: config.json m365 is invalid: " + message
                        require
                            (run.ExitCode = 1
                             && (Output.nonEmptyLines run.Stderr |> Array.exists (fun line -> line = expectedLine)))
                            (sprintf "%s: exit %d, stderr %s" name run.ExitCode (truncate (Encoding.UTF8.GetBytes run.Stderr)))
                        sprintf "%s exit 1" name)
                String.concat "; " outcomes)
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let private routingGate (root: string) (rid: string) (ghcpExecutable: string) (results: ResizeArray<SmokeCase>) =
        if rid = "win-x64" || rid = "win-arm64" then
            ()
        else
            let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0019b-gate-")

            try
                recordCase results "Goal 0019b m365 routing gate and bind" (fun () ->
                    let home = Path.Combine(scratch.FullName, "home")
                    let port, child =
                        startGhcpWithEnv root ghcpExecutable
                            [ ("GHCP_HOME", Some home) ]
                            [ "--upstream"; "m365"; "--host"; "0.0.0.0" ]
                    withChild child (fun _ ->
                        let log = if File.Exists child.LogPath then File.ReadAllText child.LogPath else ""
                        let logLines = Output.nonEmptyLines log
                        let warning =
                            "Ignoring --host \"0.0.0.0\": an M365-only target listens on 127.0.0.1 because its credential is bound to this machine."
                        let exposure =
                            "ghcp: warning: binding 0.0.0.0 exposes the proxy to the network; every client that can reach it can spend the Copilot quota of the signed-in account."
                        require (logLines |> Array.exists (fun line -> line = "ghcp: warning: " + warning))
                            (sprintf "missing bind warning: %s" (truncate (Encoding.UTF8.GetBytes log)))
                        require (not (logLines |> Array.exists (fun line -> line = exposure)))
                            (sprintf "non-loopback bind warning leaked: %s" (truncate (Encoding.UTF8.GetBytes log)))

                        use client = createClient ()
                        client.Timeout <- timeout
                        let url = localUrl port
                        let health = client.GetAsync(url + "/health").GetAwaiter().GetResult()
                        use healthResponse = health
                        let healthStatus = int healthResponse.StatusCode
                        require (healthStatus = 200) (sprintf "GET /health returned %d" healthStatus)

                        let unavailable =
                            "The Microsoft 365 target is unavailable: the selected account could not obtain a gateway token; pick another account; winrt: Unavailable: M365 requires the Windows token broker; msal: Unavailable: M365 requires the Windows token broker"
                        let messagesBody =
                            """{"model":"claude-opus-5.5","max_tokens":8,"messages":[{"role":"user","content":"hi"}]}"""
                        let messages = post client (url + "/v1/messages") (Encoding.UTF8.GetBytes messagesBody)
                        require (messages.Status = 503 && errorEnvelope messages.Body = (Some "error", Some unavailable))
                            (sprintf "POST /v1/messages: %d %s" messages.Status (truncate messages.Body))

                        let responses = post client (url + "/responses") (Encoding.UTF8.GetBytes """{"model":"claude-opus-5.5","input":"hi","store":false}""")
                        require (responses.Status = 503 && errorEnvelope responses.Body = (None, Some unavailable))
                            (sprintf "POST /responses: %d %s" responses.Status (truncate responses.Body))

                        let refusalMessage =
                            "The Microsoft 365 target serves the Anthropic Messages endpoint and Responses creation only; use /v1/messages or /v1/responses."
                        let resource = post client (url + "/responses/resp_1") (Encoding.UTF8.GetBytes "{}")
                        require (resource.Status = 400 && errorEnvelope resource.Body = (None, Some refusalMessage))
                            (sprintf "POST /responses/resp_1: %d %s" resource.Status (truncate resource.Body))

                        for path in [ "/token"; "/usage" ] do
                            let response = client.GetAsync(url + path).GetAwaiter().GetResult()
                            use response = response
                            let body = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
                            require (int response.StatusCode = 400 && errorEnvelope body = (None, Some refusalMessage))
                                (sprintf "GET %s: %d %s" path (int response.StatusCode) (truncate body))

                        "loopback bind warning; health 200; messages 503 Anthropic; responses 503 OpenAI; resource/token/usage 400"))
            finally
                try
                    Directory.Delete(scratch.FullName, recursive = true)
                with _ ->
                    ()

    let run (root: string) (rid: string) (ghcpExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        configValidation root ghcpExecutable results
        routingGate root rid ghcpExecutable results
