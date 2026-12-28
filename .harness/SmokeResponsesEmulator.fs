namespace Ghcp.Harness

module SmokeResponsesEmulator =

    open System
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json
    open SmokeSupport

    let private send (client: HttpClient) (method: HttpMethod) (url: string) (body: byte[] option) : HttpResult =
        use request = new HttpRequestMessage(method, url)
        match body with
        | Some bytes ->
            let content = ByteArrayContent(bytes)
            content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
            request.Content <- content
        | None -> ()
        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        { Status = int response.StatusCode
          Body = bytes
          MediaType =
            match response.Content.Headers.ContentType with
            | null -> ""
            | contentType -> defaultArg (Option.ofObj contentType.MediaType) "" }

    let private responseId (body: byte[]) : string =
        use document = JsonDocument.Parse body
        document.RootElement.GetProperty("id").GetString()

    let private conversationId (body: byte[]) : string =
        use document = JsonDocument.Parse body
        document.RootElement.GetProperty("conversation").GetProperty("id").GetString()

    let private storeFlag (body: byte[]) : bool =
        use document = JsonDocument.Parse body
        document.RootElement.GetProperty("store").GetBoolean()

    let private streamConversation (body: byte[]) : string =
        let lines = Encoding.UTF8.GetString(body).Split('\n')
        let frame =
            lines
            |> Array.tryFind (fun line -> line.StartsWith("data: ", StringComparison.Ordinal) && line.Contains("\"response.created\"", StringComparison.Ordinal))
            |> Option.defaultWith (fun () -> failwith "missing response.created frame")
        let json = frame.Substring("data: ".Length)
        use document = JsonDocument.Parse json
        document.RootElement.GetProperty("response").GetProperty("conversation").GetProperty("id").GetString()

    let private responsesCaptures (captureDirectory: string) =
        capturedRequests captureDirectory
        |> Array.filter (fun request -> request.GetProperty("path").GetString() = "/responses")

    let private capturedPaths (captureDirectory: string) =
        capturedRequests captureDirectory
        |> Array.map (fun request -> request.GetProperty("path").GetString())

    let private upstreamInputTexts (body: string) : string list =
        use document = JsonDocument.Parse body
        document.RootElement.GetProperty("input").EnumerateArray()
        |> Seq.choose (fun item ->
            match item.TryGetProperty("content") with
            | true, content when content.ValueKind = JsonValueKind.String -> Some(content.GetString())
            | true, content when content.ValueKind = JsonValueKind.Array ->
                content.EnumerateArray()
                |> Seq.choose (fun part ->
                    match part.TryGetProperty("text") with
                    | true, text when text.ValueKind = JsonValueKind.String -> Some(text.GetString())
                    | _ -> None)
                |> String.concat ""
                |> Some
            | _ -> None)
        |> List.ofSeq

    let private createContinuationResources (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) =
        recordCase results "emulator-create-continuation-local-resources" (fun () ->
            let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0015-create-")
            try
                let home = Path.Combine(scratch.FullName, "home")
                let capture = Path.Combine(scratch.FullName, "capture")
                writeConfig home """{"responsesOfficialEmulator":true}""" false
                let mockPort, mock = startMock root mockExecutable capture []
                withChild mock (fun _ ->
                    let env =
                        [ "GHCP_HOME", Some home
                          yield! clearedProxyEnv ]
                    let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)
                    withChild proxy (fun _ ->
                        use client = createClient()
                        client.Timeout <- timeout
                        let sendJson method path body = send client method (localUrl port + path) body
                        let created =
                            sendJson HttpMethod.Post "/v1/responses"
                                (Some(Encoding.UTF8.GetBytes """{"model":"gpt-4.1","input":"first"}"""))
                        require (created.Status = 200)
                            (sprintf "create status %d, body %s" created.Status (truncate created.Body))
                        let id = responseId created.Body
                        require (id = "resp_mock") (sprintf "unexpected id %s" id)
                        require (storeFlag created.Body) "create response must decorate store:true"
                        let conversation = conversationId created.Body
                        require (conversation.StartsWith("conv_", StringComparison.Ordinal)) (sprintf "bad conversation %s" conversation)

                        let retrieved = sendJson HttpMethod.Get ("/v1/responses/" + id) None
                        require (retrieved.Status = 200) (sprintf "retrieve status %d, body %s" retrieved.Status (truncate retrieved.Body))
                        let items = sendJson HttpMethod.Get ("/v1/responses/" + id + "/input_items") None
                        require (items.Status = 200) (sprintf "input_items status %d, body %s" items.Status (truncate items.Body))

                        let continued =
                            sendJson HttpMethod.Post "/v1/responses"
                                (Some(Encoding.UTF8.GetBytes """{"model":"gpt-4.1","previous_response_id":"resp_mock","input":"second"}"""))
                        require (continued.Status = 200)
                            (sprintf "continuation status %d, body %s" continued.Status (truncate continued.Body))
                        let responses = responsesCaptures capture
                        require (responses.Length = 2) (sprintf "expected 2 /responses captures, saw %d" responses.Length)
                        let secondBody = responses.[1].GetProperty("body").GetString()
                        let texts = upstreamInputTexts secondBody
                        require (texts = [ "first"; "second" ]) (sprintf "unexpected continuation input %A" texts)

                        let deleted = sendJson HttpMethod.Delete ("/v1/responses/" + id) None
                        require (deleted.Status = 200) (sprintf "delete status %d, body %s" deleted.Status (truncate deleted.Body))
                        let missing = sendJson HttpMethod.Get ("/v1/responses/" + id) None
                        require (missing.Status = 404) (sprintf "retrieve after delete returned %d" missing.Status)

                        let tokens =
                            sendJson HttpMethod.Post "/v1/responses/input_tokens"
                                (Some(Encoding.UTF8.GetBytes """{"model":"gpt-4.1","input":"hello world"}"""))
                        require (tokens.Status = 200) (sprintf "input_tokens status %d, body %s" tokens.Status (truncate tokens.Body))
                        use tokenDoc = JsonDocument.Parse tokens.Body
                        let tokenCount = tokenDoc.RootElement.GetProperty("input_tokens").GetInt32()
                        require (tokenCount > 0) (sprintf "input_tokens %d" tokenCount)

                        let paths = capturedPaths capture
                        require (paths |> Array.forall (fun path -> path <> "/responses/input_tokens" && not (path.StartsWith("/responses/", StringComparison.Ordinal))))
                            (sprintf "resource route reached upstream: %A" paths)
                        "create, retrieve, input_items, continuation, delete, local input_tokens; 2 upstream /responses only"))
            finally
                scratch.Delete(recursive = true))

    let private streamAndBridgeCells (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) =
        recordCase results "emulator-stream-and-bridge-cells" (fun () ->
            let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0015-cells-")
            try
                let home = Path.Combine(scratch.FullName, "home")
                let capture = Path.Combine(scratch.FullName, "capture")
                writeConfig home """{"responsesOfficialEmulator":true,"responsesChatCompletionsFallback":true}""" false
                let mockPort, mock = startMock root mockExecutable capture []
                withChild mock (fun _ ->
                    let env =
                        [ "GHCP_HOME", Some home
                          yield! clearedProxyEnv ]
                    let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)
                    withChild proxy (fun _ ->
                        use client = createClient()
                        client.Timeout <- timeout
                        let sendJson method path body = send client method (localUrl port + path) body
                        let streamed =
                            sendJson HttpMethod.Post "/v1/responses"
                                (Some(Encoding.UTF8.GetBytes """{"model":"gpt-4.1","input":"stream hello","stream":true}"""))
                        require (streamed.Status = 200)
                            (sprintf "stream status %d, body %s" streamed.Status (truncate streamed.Body))
                        let conversation = streamConversation streamed.Body
                        require (conversation.StartsWith("conv_", StringComparison.Ordinal)) (sprintf "bad streamed conversation %s" conversation)
                        let streamedRetrieve = sendJson HttpMethod.Get "/v1/responses/resp_s7_b" None
                        require (streamedRetrieve.Status = 200)
                            (sprintf "stream retrieve status %d, body %s" streamedRetrieve.Status (truncate streamedRetrieve.Body))
                        let continued =
                            sendJson HttpMethod.Post "/v1/responses"
                                (Some(Encoding.UTF8.GetBytes (sprintf """{"model":"gpt-4.1","conversation":"%s","input":"after stream"}""" conversation)))
                        require (continued.Status = 200)
                            (sprintf "stream continuation status %d, body %s" continued.Status (truncate continued.Body))
                        let responses = responsesCaptures capture
                        require (responses.Length = 2) (sprintf "expected 2 /responses captures, saw %d" responses.Length)
                        let texts = upstreamInputTexts (responses.[1].GetProperty("body").GetString())
                        require (texts = [ "stream hello"; "after stream" ]) (sprintf "unexpected stream continuation input %A" texts)

                        let bridged =
                            sendJson HttpMethod.Post "/v1/responses"
                                (Some(Encoding.UTF8.GetBytes """{"model":"claude-sonnet-5","input":"bridge hello"}"""))
                        require (bridged.Status = 200)
                            (sprintf "bridge status %d, body %s" bridged.Status (truncate bridged.Body))
                        require (storeFlag bridged.Body) "bridge response must decorate store:true"
                        let bridgeId = responseId bridged.Body
                        require ((conversationId bridged.Body).StartsWith("conv_", StringComparison.Ordinal)) "bridge conversation missing"
                        let bridgeRetrieve = sendJson HttpMethod.Get ("/v1/responses/" + bridgeId) None
                        require (bridgeRetrieve.Status = 200)
                            (sprintf "bridge retrieve status %d, body %s" bridgeRetrieve.Status (truncate bridgeRetrieve.Body))

                        let messages =
                            sendJson HttpMethod.Post "/v1/responses"
                                (Some(Encoding.UTF8.GetBytes """{"model":"claude-sonnet-4.5","input":"messages hello"}"""))
                        require (messages.Status = 200)
                            (sprintf "messages status %d, body %s" messages.Status (truncate messages.Body))
                        require (storeFlag messages.Body) "messages response must decorate store:true"
                        let messageId = responseId messages.Body
                        let messageRetrieve = sendJson HttpMethod.Get ("/v1/responses/" + messageId) None
                        require (messageRetrieve.Status = 200)
                            (sprintf "messages retrieve status %d, body %s" messageRetrieve.Status (truncate messageRetrieve.Body))

                        let paths = capturedPaths capture
                        let chatCount = paths |> Array.filter ((=) "/chat/completions") |> Array.length
                        let messagesCount = paths |> Array.filter ((=) "/v1/messages") |> Array.length
                        require (chatCount = 1) (sprintf "expected 1 Chat bridge capture, saw %d" chatCount)
                        require (messagesCount = 1) (sprintf "expected 1 Messages capture, saw %d" messagesCount)
                        "stream persisted and continued; Chat bridge store:true persisted; Messages cell store:true persisted"))
            finally
                scratch.Delete(recursive = true))

    let private defaultOffPassthrough (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) =
        recordCase results "emulator-default-off-passthrough" (fun () ->
            let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0015-off-")
            try
                let home = Path.Combine(scratch.FullName, "home")
                let capture = Path.Combine(scratch.FullName, "capture")
                writeConfig home "{}" false
                let mockPort, mock = startMock root mockExecutable capture []
                withChild mock (fun _ ->
                    let env =
                        [ "GHCP_HOME", Some home
                          yield! clearedProxyEnv ]
                    let port, proxy = startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)
                    withChild proxy (fun _ ->
                        use client = createClient()
                        client.Timeout <- timeout
                        let sendJson method path body = send client method (localUrl port + path) body
                        let created =
                            sendJson HttpMethod.Post "/v1/responses"
                                (Some(Encoding.UTF8.GetBytes """{"model":"gpt-4.1","input":"hello"}"""))
                        require (created.Status = 200)
                            (sprintf "create status %d, body %s" created.Status (truncate created.Body))
                        let bodyText = Encoding.UTF8.GetString(created.Body)
                        require (not (bodyText.Contains("\"conversation\"", StringComparison.Ordinal)))
                            (sprintf "default-off response gained conversation: %s" bodyText)
                        require (not (bodyText.Contains("\"store\"", StringComparison.Ordinal)))
                            (sprintf "default-off response gained store: %s" bodyText)
                        let responses = responsesCaptures capture
                        require (responses.Length = 1) (sprintf "expected 1 /responses capture, saw %d" responses.Length)
                        use createDoc = JsonDocument.Parse (responses.[0].GetProperty("body").GetString())
                        require (not (createDoc.RootElement.GetProperty("store").GetBoolean()))
                            "default-off upstream create must carry store:false"

                        let retrieved = sendJson HttpMethod.Get "/v1/responses/resp_mock" None
                        require (retrieved.Status = 200)
                            (sprintf "forwarded retrieve status %d, body %s" retrieved.Status (truncate retrieved.Body))
                        let paths = capturedPaths capture
                        let forwarded = paths |> Array.filter ((=) "/responses/resp_mock") |> Array.length
                        require (forwarded = 1) (sprintf "expected forwarded retrieve capture, saw %A" paths)
                        "default off: store:false upstream, undecorated body, resource retrieve forwarded"))
            finally
                scratch.Delete(recursive = true))

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        createContinuationResources root ghcpExecutable mockExecutable results
        streamAndBridgeCells root ghcpExecutable mockExecutable results
        defaultOffPassthrough root ghcpExecutable mockExecutable results
