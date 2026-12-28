namespace Ghcp.Harness

module SmokeEmbeddingsImages =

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
        recordCase results "smoke-embeddings" (fun () ->
            startScratch "ghcp-smoke-0014a-embeddings-" (fun scratch ->
                let home = Path.Combine(scratch.FullName, "home")
                let capture = Path.Combine(scratch.FullName, "capture")
                writeConfig home "{}" false
                let mockPort, mock = startMock root mockExecutable capture []

                withChild mock (fun _ ->
                    use client = createClient ()
                    client.Timeout <- timeout
                    let env = [ "GHCP_HOME", Some home; yield! clearedProxyEnv ]
                    let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)

                    withChild proxy (fun _ ->
                        let requestBody = Encoding.UTF8.GetBytes("""{"input":"hello","model":"mock-embedding"}""")
                        let response = post client (localUrl port + "/embeddings") requestBody
                        require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
                        require (response.MediaType = "application/json") (sprintf "media type %s" response.MediaType)
                        use responseDocument = JsonDocument.Parse response.Body
                        let data = responseDocument.RootElement.GetProperty("data")
                        require (data.GetArrayLength() > 0) (sprintf "unexpected embeddings body %s" (truncate response.Body))
                        require (data.[0].GetProperty("object").GetString() = "embedding")
                            (sprintf "unexpected embeddings body %s" (truncate response.Body))
                        let requests = capturedRequests capture
                                                  |> Array.filter (fun request -> request.GetProperty("path").GetString() = "/embeddings")
                        require (requests.Length = 1) (sprintf "expected one capture on /embeddings, saw %d" requests.Length)
                        let upstreamBody = requests.[0].GetProperty("body").GetString()
                        use upstreamDocument = JsonDocument.Parse upstreamBody
                        let input = upstreamDocument.RootElement.GetProperty("input")
                        require (input.ValueKind = JsonValueKind.Array && input.GetArrayLength() = 1
                                 && input.[0].GetString() = "hello"
                                 && upstreamDocument.RootElement.GetProperty("model").GetString() = "mock-embedding")
                            (sprintf "unexpected upstream body %s" upstreamBody)
                        "200, normalized string input forwarded as an array to /embeddings"))))

        recordCase results "smoke-images" (fun () ->
            startScratch "ghcp-smoke-0014a-images-" (fun scratch ->
                let home = Path.Combine(scratch.FullName, "home")
                let capture = Path.Combine(scratch.FullName, "capture")
                writeConfig home "{}" false
                let mockPort, mock = startMock root mockExecutable capture []

                withChild mock (fun _ ->
                    use client = createClient ()
                    client.Timeout <- timeout
                    let catalog =
                        """{"data":[{"id":"image-only","supported_endpoints":["/v1/images/generations"]}]}"""
                    let control = sprintf """{"modelsBody":%s}""" (JsonSerializer.Serialize catalog)
                    postControl client (localUrl mockPort + "/__mock/control") control
                    let env = [ "GHCP_HOME", Some home; yield! clearedProxyEnv ]
                    let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)

                    withChild proxy (fun _ ->
                        let generationBody = Encoding.UTF8.GetBytes("""{"model":"image-only","prompt":"smoke"}""")
                        let generation = post client (localUrl port + "/v1/images/generations") generationBody
                        require (generation.Status = 200)
                            (sprintf "generation status %d, body %s" generation.Status (truncate generation.Body))
                        require (generation.MediaType = "application/json") (sprintf "generation media type %s" generation.MediaType)
                        use generationDocument = JsonDocument.Parse generation.Body
                        require (generationDocument.RootElement.GetProperty("data").[0].GetProperty("b64_json").GetString() = "aW1hZ2U=")
                            (sprintf "unexpected generation body %s" (truncate generation.Body))
                        let generationRequests =
                            capturedRequests capture
                            |> Array.filter (fun request -> request.GetProperty("path").GetString() = "/v1/images/generations")
                        require (generationRequests.Length = 1)
                            (sprintf "expected one capture on /v1/images/generations, saw %d" generationRequests.Length)
                        let editBody = Encoding.UTF8.GetBytes("""{"prompt":"smoke edit","images":[{"image_url":"https://example.test/a.png"}]}""")
                        let edit = post client (localUrl port + "/v1/images/edits") editBody
                        require (edit.Status = 200) (sprintf "edit status %d, body %s" edit.Status (truncate edit.Body))
                        use editDocument = JsonDocument.Parse edit.Body
                        require (editDocument.RootElement.GetProperty("data").[0].GetProperty("b64_json").GetString() = "aW1hZ2U=")
                            (sprintf "unexpected edit body %s" (truncate edit.Body))
                        let editRequests =
                            capturedRequests capture
                            |> Array.filter (fun request -> request.GetProperty("path").GetString() = "/v1/images/edits")
                        require (editRequests.Length = 1)
                            (sprintf "expected one capture on /v1/images/edits, saw %d" editRequests.Length)
                        require (editRequests.[0].GetProperty("body").GetString() = Encoding.UTF8.GetString editBody)
                            "edit body was not forwarded unchanged when model is omitted"
                        "200, generation model admitted and edit body forwarded unchanged"))))
