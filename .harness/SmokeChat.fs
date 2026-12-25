namespace Ghcp.Harness

module SmokeChat =

    open System
    open System.IO
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Net.ServerSentEvents
    open System.Text
    open System.Text.Json

    let rec private canonicalJsonEqual (left: JsonElement) (right: JsonElement) : bool =
        if left.ValueKind <> right.ValueKind then
            false
        else
            match left.ValueKind with
            | JsonValueKind.Object ->
                let leftProperties =
                    left.EnumerateObject()
                    |> Seq.map (fun property -> property.Name, property.Value)
                    |> Map.ofSeq
                let rightProperties =
                    right.EnumerateObject()
                    |> Seq.map (fun property -> property.Name, property.Value)
                    |> Map.ofSeq

                leftProperties.Count = rightProperties.Count
                && leftProperties
                   |> Map.forall (fun name value ->
                       match Map.tryFind name rightProperties with
                       | Some other -> canonicalJsonEqual value other
                       | None -> false)
            | JsonValueKind.Array ->
                let leftItems = left.EnumerateArray() |> Seq.toArray
                let rightItems = right.EnumerateArray() |> Seq.toArray

                leftItems.Length = rightItems.Length
                && Array.forall2 canonicalJsonEqual leftItems rightItems
            | JsonValueKind.Number ->
                let leftNumber = left.GetDouble()
                let rightNumber = right.GetDouble()
                leftNumber = rightNumber
            | JsonValueKind.String -> left.GetString() = right.GetString()
            | JsonValueKind.True
            | JsonValueKind.False
            | JsonValueKind.Null -> true
            | _ -> false

    let private readCapturedByPath (path: string) (captureDirectory: string) : (string * Map<string, string> * Set<string>) option =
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

                        if root.GetProperty("path").GetString() = path then
                            let headerValues =
                                match root.TryGetProperty("headerValues") with
                                | true, values ->
                                    values.EnumerateObject()
                                    |> Seq.map (fun property -> property.Name, property.Value.GetString())
                                    |> Map.ofSeq
                                | _ -> Map.empty

                            let headerNames =
                                match root.TryGetProperty("headers") with
                                | true, values ->
                                    values.EnumerateArray()
                                    |> Seq.map (fun item -> item.GetString())
                                    |> Set.ofSeq
                                | _ -> Set.empty

                            Some(root.GetProperty("body").GetString(), headerValues, headerNames)
                        else
                            None
                    with _ ->
                        None)
            |> Array.tryLast

    let s1UpstreamShape (root: string) (captureDirectory: string) : bool * string =
        let upstreamExpected = File.ReadAllText(Path.Combine(root, "bench", "scenarios", "s1", "upstream.chat.json"))

        match readCapturedByPath "/chat/completions" captureDirectory with
        | None -> false, "no captured /chat/completions request"
        | Some(body, headers, _) ->
            try
                use actual = JsonDocument.Parse body
                use expected = JsonDocument.Parse upstreamExpected
                let initiator = Map.tryFind "x-initiator" headers
                let interactionType = Map.tryFind "x-interaction-type" headers
                let shaped = canonicalJsonEqual actual.RootElement expected.RootElement
                let headerOk = initiator = Some "agent" && interactionType = Some "conversation-agent"
                shaped && headerOk,
                sprintf
                    "shaped %b, x-initiator %A, x-interaction-type %A"
                    shaped
                    initiator
                    interactionType
            with ex ->
                false, ex.Message

    let messagesUpstreamShape (root: string) (scenario: string) (captureDirectory: string) : bool * string =
        let upstreamExpected =
            File.ReadAllText(Path.Combine(root, "bench", "scenarios", scenario, "upstream.messages.json"))

        match readCapturedByPath "/v1/messages" captureDirectory with
        | None -> false, "no captured /v1/messages request"
        | Some(body, headerValues, headerNames) ->
            try
                use actual = JsonDocument.Parse body
                use expected = JsonDocument.Parse upstreamExpected
                let initiator = Map.tryFind "x-initiator" headerValues
                let hasAnthropicVersion = Set.contains "anthropic-version" headerNames
                let hasVision = Set.contains "copilot-vision-request" headerNames
                let shaped = canonicalJsonEqual actual.RootElement expected.RootElement
                let headerOk = initiator = Some "agent" && not hasAnthropicVersion && not hasVision
                shaped && headerOk,
                sprintf
                    "shaped %b, x-initiator %A, anthropic-version %b, vision %b"
                    shaped
                    initiator
                    hasAnthropicVersion
                    hasVision
            with ex ->
                false, ex.Message

    let private post (client: HttpClient) (url: string) (content: HttpContent) : int * byte[] * string =
        content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
        use request = new HttpRequestMessage(HttpMethod.Post, url)
        request.Content <- content
        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        let mediaType =
            match response.Content.Headers.ContentType with
            | null -> ""
            | value -> if isNull value.MediaType then "" else value.MediaType
        int response.StatusCode, bytes, mediaType

    let private postBytes (client: HttpClient) (url: string) (body: byte[]) =
        post client url (new ByteArrayContent(body))

    let private getBytes (client: HttpClient) (url: string) : int * byte[] =
        use response = client.GetAsync(url: string).GetAwaiter().GetResult()
        int response.StatusCode, response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()

    let private sseEventsEqual (actual: Stream) (expected: Stream) : bool =
        let readEvents stream = SseParser.Create(stream).Enumerate() |> Seq.toArray
        let left = readEvents actual
        let right = readEvents expected
        let dataEqual (leftData: string) (rightData: string) =
            if String.Equals(leftData, rightData, StringComparison.Ordinal) then true
            else
                try
                    use leftDoc = JsonDocument.Parse(leftData)
                    use rightDoc = JsonDocument.Parse(rightData)
                    canonicalJsonEqual leftDoc.RootElement rightDoc.RootElement
                with :? JsonException -> false
        right.Length > 0
        && left.Length = right.Length
        && Array.forall2
            (fun (actual: SseItem<string>) (expected: SseItem<string>) ->
                String.Equals(actual.EventType, expected.EventType, StringComparison.Ordinal)
                && String.Equals(actual.EventId, expected.EventId, StringComparison.Ordinal)
                && dataEqual actual.Data expected.Data)
            left
            right

    let responsesUpstreamShape (root: string) (captureDirectory: string) : bool * string =
        let upstreamExpected =
            File.ReadAllText(Path.Combine(root, "bench", "scenarios", "s7", "upstream.responses.json"))
        match readCapturedByPath "/responses" captureDirectory with
        | None -> false, "no captured /responses request"
        | Some(body, headerValues, headerNames) ->
            try
                use actual = JsonDocument.Parse body
                use expected = JsonDocument.Parse upstreamExpected
                let shaped = canonicalJsonEqual actual.RootElement expected.RootElement
                let initiator = Map.tryFind "x-initiator" headerValues
                let interactionType = Map.tryFind "x-interaction-type" headerValues
                let agentTaskId = Map.tryFind "x-agent-task-id" headerValues
                let clientSessionId = Map.tryFind "x-client-session-id" headerValues
                let headerOk =
                    initiator = Some "agent"
                    && interactionType = Some "conversation-subagent"
                    && agentTaskId = Some "bench-agent"
                    && clientSessionId = Some "bench-session"
                    && Set.contains "x-github-api-version" headerNames
                    && not (Set.contains "openai-beta" headerNames)
                shaped && headerOk,
                sprintf
                    "shaped %b, x-initiator %A, x-interaction-type %A, x-agent-task-id %A, x-client-session-id %A"
                    shaped initiator interactionType agentTaskId clientSessionId
            with ex -> false, ex.Message

    let runResponsesCases
        (root: string)
        (client: HttpClient)
        (ghcpPort: int)
        (captureDirectory: string)
        (addResult: string -> bool -> string -> unit)
        : unit =
        let scene fileName = SmokeSupport.scenePath root "s7" fileName
        let baseUrl = sprintf "http://127.0.0.1:%d" ghcpPort
        let s7Status, s7Body, s7Type =
            post client (baseUrl + "/v1/responses") (new StreamContent(File.OpenRead(scene "request.json")))
        use s7Expected = File.OpenRead(scene "response.client.sse")
        use s7Actual = new MemoryStream(s7Body, writable = false)
        let s7EventsMatch = sseEventsEqual s7Actual s7Expected
        addResult
            "responses-stream S7 /v1/responses"
            (s7Status = 200 && s7Type = "text/event-stream" && s7EventsMatch)
            (sprintf "status %d, %d bytes, type %s, events %b" s7Status s7Body.Length s7Type s7EventsMatch)

        let shape = responsesUpstreamShape root captureDirectory
        addResult "S7 upstream shape /v1/responses" (fst shape) (snd shape)

        let unknownStatus, unknownBody, _ =
            postBytes client (baseUrl + "/responses") (Encoding.UTF8.GetBytes """{"model":"unknown-model","input":"hi"}""")
        let unknownOk =
            try
                use document = JsonDocument.Parse unknownBody
                let error = document.RootElement.GetProperty("error")
                unknownStatus = 400
                && error.GetProperty("message").GetString() = "The selected model could not be resolved."
                && error.GetProperty("type").GetString() = "invalid_request_error"
                && error.GetProperty("param").GetString() = "model"
            with _ -> false
        addResult "responses unknown model 400" unknownOk (sprintf "status %d, body %s" unknownStatus (SmokeSupport.truncate unknownBody))

        let retrieveStatus, retrieveBody = getBytes client (baseUrl + "/v1/responses/resp_x?stream=true")
        let retrieveOk =
            try
                use document = JsonDocument.Parse retrieveBody
                let error = document.RootElement.GetProperty("error")
                retrieveStatus = 400
                && error.GetProperty("param").GetString() = "stream"
                && error.GetProperty("code").GetString() = "unsupported_streaming_retrieve"
            with _ -> false
        addResult
            "responses retrieve stream=true 400"
            retrieveOk
            (sprintf "status %d, body %s" retrieveStatus (SmokeSupport.truncate retrieveBody))

    let private checkTranslatedMessages root (client: HttpClient) url captureDirectory addResult =
        let scene fileName = SmokeSupport.scenePath root "s5" fileName
        let status, body, mediaType =
            post client url (new StreamContent(File.OpenRead(scene "request.json")))
        use actual = new MemoryStream(body, writable = false)
        use expected = File.OpenRead(scene "client.messages.sse")
        let eventsMatch = sseEventsEqual actual expected
        addResult
            "s5-messages-chat-only-client-events"
            (status = 200 && mediaType = "text/event-stream" && eventsMatch)
            (sprintf "status %d, %d bytes, type %s, events %b" status body.Length mediaType eventsMatch)

        let shapePassed, shapeDetail =
            match readCapturedByPath "/chat/completions" captureDirectory with
            | None -> false, "no captured /chat/completions request"
            | Some(body, _, _) ->
                try
                    use actual = JsonDocument.Parse body
                    use expectedStream = File.OpenRead(scene "upstream.chat.json")
                    use expected = JsonDocument.Parse expectedStream
                    let shaped = canonicalJsonEqual actual.RootElement expected.RootElement
                    let hasLimit, _ = actual.RootElement.TryGetProperty("max_completion_tokens")
                    shaped && hasLimit, sprintf "canonical shape %b, max_completion_tokens %b" shaped hasLimit
                with ex ->
                    false, sprintf "invalid captured Chat JSON (%s)" (ex.GetType().Name)
        addResult "s5-messages-chat-only-upstream-body" shapePassed shapeDetail

    let private checkPendingMessages (client: HttpClient) url captureDirectory addResult =
        let upstreamCount () =
            [ "/chat/completions"; "/responses"; "/v1/messages" ]
            |> List.sumBy (SmokeSupport.countCapturedPaths captureDirectory)
        for model, caseName in
            [ "mock-responses-only", "messages-responses-only-pending-400"
              "mock-chat-responses", "messages-chat-responses-pending-400" ] do
            let request =
                sprintf """{"model":"%s","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""" model
            let before = upstreamCount ()
            let status, body, mediaType = postBytes client url (Encoding.UTF8.GetBytes request)
            let dispatched = upstreamCount () <> before
            let passed =
                try
                    use actual = JsonDocument.Parse(ReadOnlyMemory<byte>(body))
                    let envelope = actual.RootElement
                    let error = envelope.GetProperty("error")
                    status = 400 && mediaType = "application/json" && not dispatched
                    && envelope.GetProperty("type").GetString() = "error"
                    && error.GetProperty("type").GetString() = "invalid_request_error"
                    && error.GetProperty("param").GetString() = "model"
                    && error.GetProperty("message").GetString() =
                        "Messages for this model are not supported until the Responses path exists (Goal 0009)."
                with _ -> false
            addResult
                caseName
                passed
                (sprintf "status %d, type %s, dispatched %b" status mediaType dispatched)

    let runMessagesCases
        (root: string)
        (client: HttpClient)
        (ghcpPort: int)
        (captureDirectory: string)
        (addResult: string -> bool -> string -> unit)
        : unit =
        let scene scenario fileName =
            File.ReadAllBytes(Path.Combine(root, "bench", "scenarios", scenario, fileName))

        let url = sprintf "http://127.0.0.1:%d/v1/messages" ghcpPort
        let s3Status, s3Body, s3Type = postBytes client url (scene "s3" "request.json")
        let s3Expected = scene "s3" "response.json"
        addResult
            "messages-non-stream /v1/messages"
            (s3Status = 200 && s3Body.AsSpan().SequenceEqual(s3Expected) && s3Type = "application/json")
            (sprintf "status %d, %d bytes, type %s" s3Status s3Body.Length s3Type)

        let s3Shape = messagesUpstreamShape root "s3" captureDirectory
        addResult "S3 upstream shape /v1/messages" (fst s3Shape) (snd s3Shape)

        let s4Status, s4Body, s4Type = postBytes client url (scene "s4" "request.json")
        let s4Expected = scene "s4" "response.sse"
        addResult
            "messages-stream /v1/messages"
            (s4Status = 200 && s4Body.AsSpan().SequenceEqual(s4Expected) && s4Type = "text/event-stream")
            (sprintf "status %d, %d bytes, type %s" s4Status s4Body.Length s4Type)

        let s4Shape = messagesUpstreamShape root "s4" captureDirectory
        addResult "S4 upstream shape /v1/messages" (fst s4Shape) (snd s4Shape)

        checkTranslatedMessages root client url captureDirectory addResult
        checkPendingMessages client url captureDirectory addResult

        let check404 path anthropic =
            let status, body = getBytes client (sprintf "http://127.0.0.1:%d%s" ghcpPort path)

            try
                use document = JsonDocument.Parse body
                let rootElement = document.RootElement
                let error = rootElement.GetProperty("error")
                let hasTopType, _ = rootElement.TryGetProperty("type")
                let typeText = error.GetProperty("type").GetString()
                let messageText = error.GetProperty("message").GetString()
                status = 404
                && hasTopType = anthropic
                && typeText = "not_found_error"
                && messageText = "Unknown endpoint. Check the request path.",
                sprintf "status %d, topType %b, type %s" status hasTopType typeText
            with ex ->
                false, ex.Message

        let messages404Passed, messages404Detail = check404 "/v1/messages" true
        addResult "GET /v1/messages 404 anthropic dialect" messages404Passed messages404Detail
        let nope404Passed, nope404Detail = check404 "/v1/nope" false
        addResult "GET /v1/nope 404 openai dialect" nope404Passed nope404Detail

        // The count route answers the tokenizer's number with no upstream call. `gpt-4.1` has no
        // `capabilities.tokenizer` in the mock catalog, so it counts with o200k_base and the gpt factor:
        // 3 (per message) + enc("user") + enc("hello") + 3 (reply priming) = 8, 8 * 1.10 = 9, the same value the
        // committed Fixtures/MessagesCountTokens/probe-gpt41-hello oracle pins.
        let countStatus, countBody, countType =
            postBytes
                client
                (sprintf "http://127.0.0.1:%d/v1/messages/count_tokens" ghcpPort)
                (Encoding.UTF8.GetBytes """{"model":"gpt-4.1","messages":[{"role":"user","content":"hello"}]}""")

        let countTokens =
            try
                use document = JsonDocument.Parse countBody
                match document.RootElement.TryGetProperty "input_tokens" with
                | true, value when value.ValueKind = JsonValueKind.Number -> value.GetInt64()
                | _ -> -1L
            with _ ->
                -1L

        // The handler writes `application/json`; a charset parameter would make the content type the only
        // other form this route can produce. Every String member that could express a prefix test is banned in
        // the harness, so the check enumerates both forms instead of matching a prefix.
        addResult
            "count_tokens fixed body"
            (countStatus = 200
             && (countType = "application/json" || countType = "application/json; charset=utf-8")
             && countTokens = 9L)
            (sprintf "status %d, input_tokens %d, type %s" countStatus countTokens countType)
