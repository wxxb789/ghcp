namespace Ghcp.Harness

module SmokeDecisions =

    open System
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json
    open SmokeSupport

    let private startScratch prefix action =
        let scratch = Directory.CreateTempSubdirectory(prefix)

        try
            action scratch
        finally
            scratch.Delete(recursive = true)

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        recordCase results "smoke-decisions-native" (fun () ->
            startScratch "ghcp-smoke-0014b-decisions-native-" (fun scratch ->
                let home = Path.Combine(scratch.FullName, "home")
                let capture = Path.Combine(scratch.FullName, "capture")
                writeConfig home "{}" false
                let mockPort, mock = startMock root mockExecutable capture []

                withChild mock (fun _ ->
                    use client = createClient ()
                    client.Timeout <- timeout
                    let catalog =
                        """{"data":[{"id":"mock.decisions","supported_endpoints":["/v1/decisions"]}]}"""
                    let nativeResponse =
                        """{"model":"mock.decisions","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"q0","probability":0.5},{"type":"predicate","name":"keep","probability":0.25}]}"""
                    let control =
                        sprintf """{"modelsBody":%s,"scripts":{"/v1/decisions":[{"status":200,"body":%s}]}}"""
                            (JsonSerializer.Serialize catalog) nativeResponse
                    postControl client (localUrl mockPort + "/__mock/control") control
                    let env = [ "GHCP_HOME", Some home; yield! clearedProxyEnv ]
                    let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)

                    withChild proxy (fun _ ->
                        let requestBody =
                            Encoding.UTF8.GetBytes(
                                """{"model":"mock-decisions","input":"hello","questions":[{"type":"predicate","instructions":"q"},{"type":"predicate","instructions":"p","name":"keep"}]}""")
                        let response = post client (localUrl port + "/v1/decisions") requestBody
                        require (response.Status = 200)
                            (sprintf "status %d, body %s" response.Status (truncate response.Body))
                        require (response.MediaType = "application/json") (sprintf "media type %s" response.MediaType)
                        use document = JsonDocument.Parse response.Body
                        let root = document.RootElement
                        require (root.GetProperty("model").GetString() = "mock.decisions")
                            (sprintf "unexpected decisions body %s" (truncate response.Body))
                        let answers = root.GetProperty("answers")
                        require (answers.GetArrayLength() = 2
                                 && answers.[0].GetProperty("name").ValueKind = JsonValueKind.Null
                                 && answers.[0].GetProperty("probability").GetDouble() = 0.5
                                 && answers.[1].GetProperty("name").GetString() = "keep")
                            (sprintf "unexpected decisions answers %s" (truncate response.Body))
                        let requests =
                            capturedRequests capture
                            |> Array.filter (fun request -> request.GetProperty("path").GetString() = "/v1/decisions")
                        require (requests.Length = 1)
                            (sprintf "expected one capture on /v1/decisions, saw %d" requests.Length)
                        let upstreamBody = requests.[0].GetProperty("body").GetString()
                        use upstreamDocument = JsonDocument.Parse upstreamBody
                        let upstream = upstreamDocument.RootElement
                        let questions = upstream.GetProperty("questions")
                        require (upstream.GetProperty("model").GetString() = "mock.decisions"
                                 && questions.[0].GetProperty("name").GetString() = "q0"
                                 && questions.[1].GetProperty("name").GetString() = "keep")
                            (sprintf "unexpected upstream body %s" upstreamBody)
                        "200, native model forwarded placeholders and restored answer names"))))

        recordCase results "smoke-systemone" (fun () ->
            startScratch "ghcp-smoke-0014b-systemone-" (fun scratch ->
                let home = Path.Combine(scratch.FullName, "home")
                let capture = Path.Combine(scratch.FullName, "capture")
                writeConfig home "{}" false
                let mockPort, mock = startMock root mockExecutable capture []

                withChild mock (fun _ ->
                    use client = createClient ()
                    client.Timeout <- timeout
                    let catalog =
                        """{"data":[{"id":"mock.systemone","supported_endpoints":["/v1/systemone"]}]}"""
                    let systemOneResponse =
                        """{"model":"mock.systemone","answers":{"q0":{"type":"noul","noul":0.5}},"usage":{"input_tokens":1,"output_tokens":2}}"""
                    let control =
                        sprintf """{"modelsBody":%s,"scripts":{"/v1/systemone":[{"status":200,"body":%s}]}}"""
                            (JsonSerializer.Serialize catalog) systemOneResponse
                    postControl client (localUrl mockPort + "/__mock/control") control
                    let env = [ "GHCP_HOME", Some home; yield! clearedProxyEnv ]
                    let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)

                    withChild proxy (fun _ ->
                        let requestBody =
                            Encoding.UTF8.GetBytes(
                                """{"model":"mock-systemone","state":"hello","questions":{"q0":{"type":"noul","instructions":"q"}}}""")
                        let response = post client (localUrl port + "/v1/systemone") requestBody
                        require (response.Status = 200)
                            (sprintf "status %d, body %s" response.Status (truncate response.Body))
                        require (response.MediaType = "application/json") (sprintf "media type %s" response.MediaType)
                        use document = JsonDocument.Parse response.Body
                        let root = document.RootElement
                        require (root.GetProperty("model").GetString() = "mock.systemone"
                                 && root.GetProperty("answers").GetProperty("q0").GetProperty("noul").GetDouble() = 0.5)
                            (sprintf "unexpected systemone body %s" (truncate response.Body))
                        let requests =
                            capturedRequests capture
                            |> Array.filter (fun request -> request.GetProperty("path").GetString() = "/v1/systemone")
                        require (requests.Length = 1)
                            (sprintf "expected one capture on /v1/systemone, saw %d" requests.Length)
                        let upstreamBody = requests.[0].GetProperty("body").GetString()
                        use upstreamDocument = JsonDocument.Parse upstreamBody
                        let upstream = upstreamDocument.RootElement
                        require (upstream.GetProperty("model").GetString() = "mock.systemone"
                                 && upstream.GetProperty("state").GetString() = "hello"
                                 && upstream.GetProperty("questions").GetProperty("q0").GetProperty("type").GetString() = "noul")
                            (sprintf "unexpected upstream body %s" upstreamBody)
                        "200, System One model rewritten and validated answers echoed"))))
