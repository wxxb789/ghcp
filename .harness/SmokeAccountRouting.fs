namespace Ghcp.Harness

module SmokeAccountRouting =

    open System
    open System.Diagnostics
    open System.IO
    open System.Net.Http
    open System.Text
    open SmokeSupport

    type private RouteResponse =
        { Status: int
          Body: byte[]
          MediaType: string
          HasRetryAfter: bool }

    let private send
        (client: HttpClient)
        (url: string)
        (host: string)
        (forwardedHost: string option)
        (path: string)
        : RouteResponse =
        use request = new HttpRequestMessage(HttpMethod.Get, url + path)
        request.Headers.Host <- host

        match forwardedHost with
        | Some value -> request.Headers.TryAddWithoutValidation("X-Forwarded-Host", value) |> ignore
        | None -> ()

        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let body = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        let mediaType =
            if isNull response.Content.Headers.ContentType then ""
            else defaultArg (Option.ofObj response.Content.Headers.ContentType.MediaType) ""
        { Status = int response.StatusCode
          Body = body
          MediaType = mediaType
          HasRetryAfter = not (isNull response.Headers.RetryAfter) }

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0013a-")

        try
            let home = Path.Combine(scratch.FullName, "home")
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let config =
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a"}}}"""
            let mockPort, mock = startMock root mockExecutable capture [ "--device-script"; "token" ]

            try
                let mockUrl = localUrl mockPort
                let baseEnv =
                    [ "GHCP_HOME", Some home
                      "GHCP_GITHUB_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_API_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_TOKEN", None
                      "GHCP_USE_ENV_PROXY", None
                      "NO_COLOR", Some "1"
                      yield! editorOffEnv
                      yield! clearedProxyEnv ]

                let authRun =
                    Proc.runCapture root baseEnv (Some(TimeSpan.FromSeconds 30.0)) (Proc.publishedExecutable root ghcpExecutable)
                        [ "auth"; "--account"; "a" ]
                require (authRun.ExitCode = 0) (sprintf "ghcp auth exited %d: %s" authRun.ExitCode (truncate (Encoding.UTF8.GetBytes authRun.Stderr)))
                require (File.Exists(Path.Combine(home, "credentials.json"))) "auth did not write credentials.json"
                writeConfig home config false

                recordCase results "Goal 0013a hostname routing and 421" (fun () ->
                    let port, proxy =
                        startGhcpWithEnv root ghcpExecutable baseEnv
                            [ "--github-api-base-url"; mockUrl; "--github-base-url"; mockUrl ]
                    withChild proxy (fun _ ->
                        use client = createClient ()
                        client.Timeout <- timeout
                        let url = localUrl port
                        let models = send client url "127.0.0.1" None "/models"
                        require (models.Status = 200) (sprintf "Host 127.0.0.1 returned %d: %s" models.Status (truncate models.Body))
                        let modelsLocal =
                            send client url "localhost" (Some "unknown.localhost") "/models"
                        require (modelsLocal.Status = 200) (sprintf "forwarded host affected selection: %d: %s" modelsLocal.Status (truncate modelsLocal.Body))
                        let modelsAccount = send client url "a.localhost" None "/models"
                        require (modelsAccount.Status = 200) (sprintf "Host a.localhost returned %d: %s" modelsAccount.Status (truncate modelsAccount.Body))
                        let before = capturedRequests capture |> Array.length
                        let expected =
                            Encoding.UTF8.GetBytes
                                """{"error":{"message":"No account is configured for hostname \"unknown.localhost\".","type":"invalid_request_error"}}"""
                        let check421 label response =
                            require (response.Status = 421) (sprintf "%s: status %d, body %s" label response.Status (truncate response.Body))
                            require (bytesEqual response.Body expected) (sprintf "%s: body %s" label (truncate response.Body))
                            require (response.MediaType = "application/json") (sprintf "%s: media type %s" label response.MediaType)
                            require (not response.HasRetryAfter) (sprintf "%s: unexpected Retry-After" label)
                        check421 "unknown host" (send client url "unknown.localhost" None "/models")
                        let afterUnknown = capturedRequests capture |> Array.length
                        require (afterUnknown = before) (sprintf "unknown host reached upstream: %d -> %d" before afterUnknown)
                        check421 "unknown host with forwarded localhost"
                            (send client url "unknown.localhost" (Some "localhost") "/models")
                        let afterForwarded = capturedRequests capture |> Array.length
                        require (afterForwarded = before) (sprintf "forwarded unknown host reached upstream: %d -> %d" before afterForwarded)
                        "Host 127.0.0.1/localhost/a.localhost 200; forwarded host ignored; unknown host 421 with exact body and zero upstream")
                    |> fun detail ->
                        sprintf "%s; mock requests %d" detail (capturedRequests capture |> Array.length))

                recordCase results "Goal 0013a routing rejects process-wide credential overrides" (fun () ->
                    let flagRun =
                        Proc.runCapture root baseEnv (Some(TimeSpan.FromSeconds 30.0)) (Proc.publishedExecutable root ghcpExecutable)
                            [ "start"; "--github-token"; "ghu_FAKE_override" ]
                    let flagMessage =
                        "--github-token cannot be used with accountRouting because it is not bound to a named account."
                    require (flagRun.ExitCode = 1)
                        (sprintf "--github-token override exited %d: %s" flagRun.ExitCode (truncate (Encoding.UTF8.GetBytes flagRun.Stderr)))
                    require (Output.nonEmptyLines flagRun.Stderr |> Array.exists (fun line -> line = "ghcp: " + flagMessage))
                        (sprintf "missing --github-token refusal: %s" (truncate (Encoding.UTF8.GetBytes flagRun.Stderr)))
                    let envRun =
                        Proc.runCapture root (baseEnv @ [ ("GHCP_GITHUB_TOKEN", Some "ghu_FAKE_override") ])
                            (Some(TimeSpan.FromSeconds 30.0)) (Proc.publishedExecutable root ghcpExecutable) [ "start" ]
                    let envMessage =
                        "GHCP_GITHUB_TOKEN cannot be used with accountRouting because it is not bound to a named account."
                    require (envRun.ExitCode = 1)
                        (sprintf "GHCP_GITHUB_TOKEN override exited %d: %s" envRun.ExitCode (truncate (Encoding.UTF8.GetBytes envRun.Stderr)))
                    require (Output.nonEmptyLines envRun.Stderr |> Array.exists (fun line -> line = "ghcp: " + envMessage))
                        (sprintf "missing GHCP_GITHUB_TOKEN refusal: %s" (truncate (Encoding.UTF8.GetBytes envRun.Stderr)))
                    "--github-token and GHCP_GITHUB_TOKEN both exit 1 with the exact refusal")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()
