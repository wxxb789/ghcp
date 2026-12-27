namespace Ghcp.Harness

module SmokeCrossWireFallback =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open SmokeSupport

    let private isGenerationPath (path: string) =
        path = "/chat/completions" || path = "/v1/messages" || path = "/responses"

    let private generationCaptures (captureDirectory: string) =
        capturedRequests captureDirectory
        |> Array.filter (fun request -> isGenerationPath (request.GetProperty("path").GetString()))

    let private capturesAt (captureDirectory: string) (path: string) =
        generationCaptures captureDirectory
        |> Array.filter (fun request -> request.GetProperty("path").GetString() = path)

    let private bodyOf (request: JsonElement) = request.GetProperty("body").GetString()

    let private modelOf (body: string) =
        use document = JsonDocument.Parse body
        document.RootElement.GetProperty("model").GetString()

    let private responseModel (bytes: byte[]) =
        use document = JsonDocument.Parse bytes
        document.RootElement.GetProperty("model").GetString()

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        let scenario
            (name: string)
            (config: string)
            (script: string)
            (check: (string -> string -> HttpResult) -> string -> string)
            =
            recordCase results name (fun () ->
                let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0011c-")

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
                        let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)
                        let control = postControl client (localUrl mockPort + "/__mock/control")

                        withChild proxy (fun _ ->
                            control script
                            let send (path: string) (body: string) : HttpResult =
                                post client (localUrl port + path) (Encoding.UTF8.GetBytes body)
                            check send capture))
                finally
                    scratch.Delete(recursive = true))

        scenario
            "cross-wire-overload-fallback"
            """{"overloadFallbacks":{"gpt-4.1":"claude-sonnet-4.5"},"upstreamQueueMaxRetries":0}"""
            """{"scripts":{"/chat/completions":[{"status":529}],"/v1/messages":[{"status":200}]}}"""
            (fun send capture ->
                let response = send "/v1/chat/completions" """{"model":"gpt-4.1","messages":[{"role":"user","content":"hi"}],"max_completion_tokens":128}"""
                require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
                let disclosed = responseModel response.Body
                require (disclosed = "claude-sonnet-4.5") (sprintf "unexpected disclosed model %s" disclosed)
                let all = generationCaptures capture
                require (all.Length = 2) (sprintf "expected 2 total generation captures, saw %d" all.Length)
                let chat = capturesAt capture "/chat/completions"
                let messages = capturesAt capture "/v1/messages"
                require (chat.Length = 1) (sprintf "expected one /chat/completions capture, saw %d" chat.Length)
                require (messages.Length = 1) (sprintf "expected one /v1/messages capture, saw %d" messages.Length)
                require (modelOf (bodyOf chat.[0]) = "gpt-4.1") "source capture was not gpt-4.1"
                let messagesBody = bodyOf messages.[0]
                require (modelOf messagesBody = "claude-sonnet-4.5") "target capture was not claude-sonnet-4.5"
                use document = JsonDocument.Parse messagesBody
                let maxTokens = document.RootElement.GetProperty("max_tokens").GetInt32()
                require (maxTokens = 128) (sprintf "expected max_tokens 128, saw %d" maxTokens)
                sprintf "200, 2 captures: /chat/completions gpt-4.1 then /v1/messages claude-sonnet-4.5 max_tokens 128; model %s" disclosed)

        scenario
            "cross-wire-overload-reach-off"
            """{"overloadFallbacks":{"gpt-4.1":"claude-sonnet-4.5"},"crossWireReach":false,"upstreamQueueMaxRetries":0}"""
            """{"scripts":{"/chat/completions":[{"status":529},{"status":200}]}}"""
            (fun send capture ->
                let response = send "/v1/chat/completions" """{"model":"gpt-4.1","messages":[{"role":"user","content":"hi"}]}"""
                require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
                let disclosed = responseModel response.Body
                require (disclosed = "claude-sonnet-4.5") (sprintf "unexpected disclosed model %s" disclosed)
                let all = generationCaptures capture
                require (all.Length = 2) (sprintf "expected 2 total generation captures, saw %d" all.Length)
                let chat = capturesAt capture "/chat/completions"
                require (chat.Length = 2) (sprintf "expected two /chat/completions captures, saw %d" chat.Length)
                let models = chat |> Array.map (fun request -> modelOf (bodyOf request))
                require (models = [| "gpt-4.1"; "claude-sonnet-4.5" |]) (sprintf "unexpected upstream models %A" models)
                require ((capturesAt capture "/v1/messages").Length = 0) "reach-off must not capture /v1/messages"
                sprintf "200, 2 captures on /chat/completions (gpt-4.1 then claude-sonnet-4.5), 0 /v1/messages; model %s" disclosed)
