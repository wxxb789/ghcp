namespace Ghcp.Harness

module SmokeModelRouting =

    open System
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json
    open SmokeSupport

    let private capturedModels (captureDirectory: string) (path: string) : string array =
        capturedRequests captureDirectory
        |> Array.filter (fun request -> request.GetProperty("path").GetString() = path)
        |> Array.choose (fun request ->
            let body = request.GetProperty("body").GetString()

            if isNull body then
                None
            else
                use document = JsonDocument.Parse body
                document.RootElement.GetProperty("model").GetString() |> Some)

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        let scenario name config path (request: string) expectedPath expectedModel =
            recordCase results name (fun () ->
                let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0011a-")

                try
                    let home = Path.Combine(scratch.FullName, "home")
                    let capture = Path.Combine(scratch.FullName, "capture")
                    writeConfig home config false
                    let mockPort, mock = startMock root mockExecutable capture []

                    withChild mock (fun _ ->
                        use client = createClient ()
                        client.Timeout <- timeout
                        let env =
                            [ "GHCP_HOME", Some home
                              "MODEL_FALLBACK_CLAUDE_OPUS", None
                              "MODEL_FALLBACK_CLAUDE_SONNET", None
                              "MODEL_FALLBACK_CLAUDE_HAIKU", None
                              yield! clearedProxyEnv ]
                        let port, proxy =
                            startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)

                        withChild proxy (fun _ ->
                            let response = post client (localUrl port + path) (Encoding.UTF8.GetBytes request)
                            require (response.Status = 200)
                                (sprintf "status %d, body %s" response.Status (truncate response.Body))
                            let models = capturedModels capture expectedPath
                            require (models.Length = 1)
                                (sprintf "expected one capture on %s, saw %d" expectedPath models.Length)
                            require (models.[0] = expectedModel)
                                (sprintf "expected upstream model %s, saw %s" expectedModel models.[0])
                            sprintf "200, one capture on %s with model %s" expectedPath models.[0]))
                finally
                    scratch.Delete(recursive = true))

        scenario
            "model-rewrite-config"
            """{"modelRewrites":[{"from":"legacy-*","to":"gpt-4.1"}]}"""
            "/v1/chat/completions"
            """{"model":"legacy-model","messages":[{"role":"user","content":"hi"}]}"""
            "/chat/completions"
            "gpt-4.1"

        scenario
            "compact-small-model"
            """{"smallModel":"claude-haiku-4.5","compactUseSmallModel":true}"""
            "/v1/messages"
            """{"model":"claude-sonnet-4.5","max_tokens":16,"system":"You are a helpful AI assistant tasked with summarizing conversations.","messages":[{"role":"user","content":"summarize this"}]}"""
            "/v1/messages"
            "claude-haiku-4.5"

        scenario
            "family-fallback-chat"
            "{}"
            "/v1/chat/completions"
            """{"model":"claude-opus-4-1-20250805","messages":[{"role":"user","content":"hi"}]}"""
            "/chat/completions"
            "claude-opus-5.5"
