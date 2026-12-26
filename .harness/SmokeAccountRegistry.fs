namespace Ghcp.Harness

module SmokeAccountRegistry =

    open System
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json
    open SmokeSupport

    type private Response =
        { Status: int
          Body: byte[] }

    let private send (client: HttpClient) (url: string) (host: string) (forwardedHost: string option) =
        use request = new HttpRequestMessage(HttpMethod.Get, url + "/models")
        request.Headers.Host <- host

        match forwardedHost with
        | Some value -> request.Headers.TryAddWithoutValidation("X-Forwarded-Host", value) |> ignore
        | None -> ()

        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)

        { Status = int response.StatusCode
          Body = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult() }

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0013b-")

        try
            let home = Path.Combine(scratch.FullName, "home")
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture [ "--device-script"; "token" ]

            try
                let mockUrl = localUrl mockPort
                let envFor targetHome =
                    [ "GHCP_HOME", Some targetHome
                      "GHCP_GITHUB_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_API_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_TOKEN", None
                      "GHCP_USE_ENV_PROXY", None
                      "NO_COLOR", Some "1"
                      yield! editorOffEnv
                      yield! clearedProxyEnv ]

                recordCase results "Goal 0013b single-account migration and GHE rejection" (fun () ->
                    let homeEnv = envFor home
                    let authRun =
                        Proc.runCapture root homeEnv (Some(TimeSpan.FromSeconds 30.0)) (Proc.publishedExecutable root ghcpExecutable)
                            [ "auth" ]
                    require (authRun.ExitCode = 0)
                        (sprintf "ghcp auth exited %d: %s" authRun.ExitCode (truncate (Encoding.UTF8.GetBytes authRun.Stderr)))
                    let credentialsPath = Path.Combine(home, "credentials.json")
                    require (File.Exists credentialsPath) "auth did not write credentials.json"
                    let credentialsBefore = File.ReadAllBytes credentialsPath
                    writeConfig home """{"unknownSibling":{"kept":true}}""" false

                    let port, proxy =
                        startGhcpWithEnv root ghcpExecutable homeEnv
                            [ "--github-api-base-url"; mockUrl; "--github-base-url"; mockUrl ]

                    let _ = withChild proxy (fun _ ->
                        let url = localUrl port
                        let expectedConfig =
                            String.concat "\n"
                                [ "{"
                                  "  \"unknownSibling\": {\"kept\":true},"
                                  "  \"accountRouting\": {"
                                  "    \"baseHostname\": \"localhost\","
                                  "    \"defaultAccount\": \"default\","
                                  "    \"hostnames\": {"
                                  "      \"default-account.localhost\": \"default\""
                                  "    }"
                                  "  }"
                                  "}" ]
                        let configText = File.ReadAllText(Path.Combine(home, "config.json"))
                        require (configText = expectedConfig)
                            (sprintf "config.json mismatch: %s" (truncate (Encoding.UTF8.GetBytes configText)))
                        let credentialsAfter = File.ReadAllBytes credentialsPath
                        require (bytesEqual credentialsBefore credentialsAfter) "credentials.json bytes changed"
                        use client = createClient ()
                        client.Timeout <- timeout
                        let expected421 =
                            Encoding.UTF8.GetBytes
                                """{"error":{"message":"No account is configured for hostname \"unknown.localhost\".","type":"invalid_request_error"}}"""

                        for host in [ "127.0.0.1"; "localhost"; "default-account.localhost" ] do
                            let response = send client url host None
                            require (response.Status = 200)
                                (sprintf "Host %s returned %d: %s" host response.Status (truncate response.Body))

                        let before = capturedRequests capture |> Array.length
                        let unknown = send client url "unknown.localhost" None
                        require (unknown.Status = 421)
                            (sprintf "unknown host returned %d: %s" unknown.Status (truncate unknown.Body))
                        require (bytesEqual unknown.Body expected421)
                            (sprintf "unknown host body %s" (truncate unknown.Body))
                        let forwarded = send client url "unknown.localhost" (Some "localhost")
                        require (forwarded.Status = 421)
                            (sprintf "forwarded unknown host returned %d: %s" forwarded.Status (truncate forwarded.Body))
                        require (bytesEqual forwarded.Body expected421)
                            (sprintf "forwarded unknown host body %s" (truncate forwarded.Body))
                        let after = capturedRequests capture |> Array.length
                        require (after = before) (sprintf "unknown host reached upstream: %d -> %d" before after)
                        "migrated config exact; credentials bytes unchanged; loopback/base/dedicated 200; unknown 421 with zero upstream")

                    let routingRun =
                        Proc.runCapture root homeEnv (Some(TimeSpan.FromSeconds 30.0)) (Proc.publishedExecutable root ghcpExecutable)
                            [ "start"; "--ghe-domain"; "company.ghe.com" ]
                    let message =
                        "--ghe-domain cannot be used with accountRouting; configure the tenant on each named credential."
                    require (routingRun.ExitCode = 1)
                        (sprintf "routing --ghe-domain exited %d: %s" routingRun.ExitCode (truncate (Encoding.UTF8.GetBytes routingRun.Stderr)))
                    require (Output.nonEmptyLines routingRun.Stderr |> Array.exists (fun line -> line = "ghcp: " + message))
                        (sprintf "missing --ghe-domain refusal: %s" (truncate (Encoding.UTF8.GetBytes routingRun.Stderr)))
                    "migrated config exact; credentials bytes unchanged; loopback/base/dedicated 200; unknown 421 with zero upstream; routing --ghe-domain refused")

                recordCase results "Goal 0013b GHE auth stores normalized domain" (fun () ->
                    let gheHome = Path.Combine(scratch.FullName, "ghe-home")
                    let run =
                        Proc.runCapture root (envFor gheHome) (Some(TimeSpan.FromSeconds 30.0))
                            (Proc.publishedExecutable root ghcpExecutable)
                            [ "auth"; "--account"; "work"; "--ghe-domain"; "Company.GHE.com"
                              "--github-base-url"; mockUrl; "--github-api-base-url"; mockUrl ]
                    require (run.ExitCode = 0)
                        (sprintf "ghcp auth exited %d: %s" run.ExitCode (truncate (Encoding.UTF8.GetBytes run.Stderr)))
                    let credentialsPath = Path.Combine(gheHome, "credentials.json")
                    require (File.Exists credentialsPath) "GHE auth did not write credentials.json"
                    use document = JsonDocument.Parse(File.ReadAllText(credentialsPath))
                    let mutable accountElement = Unchecked.defaultof<JsonElement>
                    require
                        (document.RootElement.TryGetProperty("accounts", &accountElement)
                         && accountElement.TryGetProperty("work", &accountElement))
                        "credentials.json missing accounts.work"
                    let mutable domainElement = Unchecked.defaultof<JsonElement>
                    require (accountElement.TryGetProperty("gheDomain", &domainElement)) "account work missing gheDomain"
                    let domain = domainElement.GetString()
                    require (domain = "company.ghe.com") (sprintf "gheDomain was %A" domain)
                    let configPath = Path.Combine(gheHome, "config.json")
                    if File.Exists configPath then
                        use config = JsonDocument.Parse(File.ReadAllText(configPath))
                        let mutable gheElement = Unchecked.defaultof<JsonElement>
                        require
                            (not (config.RootElement.TryGetProperty("gheDomain", &gheElement)))
                            "config.json gained a top-level gheDomain"
                    "auth --account work stored company.ghe.com without config.json gheDomain")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()
