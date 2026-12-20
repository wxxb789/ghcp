namespace Ghcp.Harness

module SmokeRecovery =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open SmokeSupport

    let private chatPath = "/chat/completions"
    let private messagesPath = "/v1/messages"

    let private captures (directory: string) (path: string) (select: JsonElement -> 'a) : 'a array =
        [| for file in Directory.EnumerateFiles(directory, "requests-*.jsonl") do
               for line in File.ReadLines file do
                   use entry = JsonDocument.Parse line
                   let request = entry.RootElement

                   if request.GetProperty("path").GetString() = path then
                       select request |]

    let private requireError (response: HttpResult) status (message: string) (errorType: string) =
        require (response.Status = status) (sprintf "expected status %d, got %d: %s" status response.Status (truncate response.Body))
        use document = JsonDocument.Parse(response.Body)
        let error = document.RootElement.GetProperty("error")
        require
            (String.Equals(error.GetProperty("message").GetString(), message, StringComparison.Ordinal)
             && String.Equals(error.GetProperty("type").GetString(), errorType, StringComparison.Ordinal))
            ("unexpected error: " + truncate response.Body)

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        let chatRequest = File.ReadAllBytes(scenePath root "s1" "request.json")

        let scenario name config arguments run =
            recordCase results name (fun () ->
                let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0012-")

                try
                    let home = Path.Combine(scratch.FullName, "home")
                    let capture = Path.Combine(scratch.FullName, "capture")
                    writeConfig home config false
                    let mockPort, mock = startMock root mockExecutable capture []

                    withChild mock (fun _ ->
                        use client = createClient ()
                        client.Timeout <- timeout
                        let env = ("GHCP_HOME", Some home) :: clearedProxyEnv
                        let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort @ arguments)
                        let control = postControl client (localUrl mockPort + "/__mock/control")
                        let send path = post client (localUrl port + path)
                        withChild proxy (fun _ -> run control send capture))
                finally
                    scratch.Delete(recursive = true))

        scenario "upstream-429 passthrough" """{"upstreamQueueMaxRetries":0}""" [] (fun control send capture ->
            control """{"errorStatus":429}"""
            let response = send ("/v1" + chatPath) chatRequest
            requireError response 429 "mock upstream error" "upstream_error"
            let calls = countCapturedPaths capture chatPath
            require (calls = 1 && bytesEqual response.Body mockErrorBody) (sprintf "%d calls, body %s" calls (truncate response.Body))
            "429, unchanged upstream body, 1 call")

        scenario "upstream-429 then 200" "{}" [] (fun control send capture ->
            control """{"scripts":{"/chat/completions":[{"status":429},{"status":200}]}}"""
            let response = send ("/v1" + chatPath) chatRequest
            let hashes = captures capture chatPath (fun request -> request.GetProperty("bodySha256").GetString())

            require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
            require
                (hashes.Length = 2 && not (isNull hashes.[0]) && hashes.[0].Length = 64 && hashes.[0] = hashes.[1])
                (sprintf "expected two identical body SHA-256 hashes, saw %A" hashes)
            "200, 2 upstream calls with identical body SHA-256")

        scenario
            "upstream-529 overload fallback"
            """{"overloadFallbacks":{"claude-opus-5.5":"claude-sonnet-4.5"}}"""
            []
            (fun control send capture ->
                control """{"scripts":{"/v1/messages":[{"status":529},{"status":529},{"status":200}]}}"""
                let request =
                    Encoding.UTF8.GetBytes
                        """{"model":"claude-opus-5.5","max_tokens":10,"messages":[{"role":"user","content":"Hello"}]}"""

                let response = send messagesPath request
                require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
                use document = JsonDocument.Parse(response.Body)
                let model = document.RootElement.GetProperty("model").GetString()
                let models =
                    captures capture messagesPath (fun request ->
                        use body = JsonDocument.Parse(request.GetProperty("body").GetString())
                        body.RootElement.GetProperty("model").GetString())

                require (models = [| "claude-opus-5.5"; "claude-opus-5.5"; "claude-sonnet-4.5" |]) (sprintf "unexpected upstream models: %A" models)
                require (model = "claude-sonnet-4.5") (sprintf "unexpected disclosed model: %s" model)
                sprintf "200, 2 source calls, 1 fallback to %s" model)

        scenario "request rate-limit" "{}" [ "--rate-limit"; "30" ] (fun _ send capture ->
            let first = send ("/v1" + chatPath) chatRequest
            require (first.Status = 200) (sprintf "first request status %d, body %s" first.Status (truncate first.Body))
            let next = send ("/v1" + chatPath) chatRequest
            requireError next 429 "Rate limit exceeded" "rate_limit_error"
            let calls = countCapturedPaths capture chatPath
            require (calls = 1) (sprintf "expected one upstream call, saw %d" calls)
            "200 then 429 Rate limit exceeded, 1 upstream call")
