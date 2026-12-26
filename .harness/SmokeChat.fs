namespace Ghcp.Harness

module SmokeChat =

    open System
    open System.IO
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Net.ServerSentEvents
    open System.Text
    open System.Text.Json
    open System.Text.Json.Nodes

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

    /// Compares two scenario bodies while ignoring the root `model` member: that is the one field the
    /// two translated smoke rows legitimately differ on.
    let private sameBodyIgnoringModel (left: JsonElement) (right: JsonElement) : bool =
        let fields (element: JsonElement) =
            [ for property in element.EnumerateObject() do
                if property.Name <> "model" then
                    yield property.Name, property.Value ]

        let leftFields = fields left
        let rightFields = fields right

        List.map fst leftFields = List.map fst rightFields
        && List.forall2 (fun (_, leftValue) (_, rightValue) -> canonicalJsonEqual leftValue rightValue) leftFields rightFields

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

    let private chatSseSummary (body: byte[]) : bool * string =
        try
            use stream = new MemoryStream(body, writable = false)
            let events = SseParser.Create(stream).Enumerate() |> Seq.toArray
            let hasDone = events |> Array.exists (fun item -> item.Data = "[DONE]")
            let text =
                events
                |> Array.choose (fun item ->
                    if item.Data.StartsWith("{", StringComparison.Ordinal) then
                        try
                            use document = JsonDocument.Parse item.Data
                            match document.RootElement.TryGetProperty("choices") with
                            | true, choices when choices.ValueKind = JsonValueKind.Array ->
                                let mutable chunk = ""
                                for choice in choices.EnumerateArray() do
                                    match choice.TryGetProperty("delta") with
                                    | true, delta ->
                                        match delta.TryGetProperty("content") with
                                        | true, content when content.ValueKind = JsonValueKind.String ->
                                            chunk <- chunk + content.GetString()
                                        | _ -> ()
                                    | _ -> ()
                                if chunk.Length > 0 then Some chunk else None
                            | _ -> None
                        with _ -> None
                    else
                        None)
                |> String.concat ""
            hasDone, text
        with _ -> false, ""

    let private truncateText (text: string) : string =
        if text.Length <= 160 then text else text.Substring(0, 160) + "..."

    let runCrossWireCases
        (root: string)
        (client: HttpClient)
        (ghcpPort: int)
        (captureDirectory: string)
        (addResult: string -> bool -> string -> unit)
        : unit =
        let baseUrl = sprintf "http://127.0.0.1:%d" ghcpPort

        let chatResponsesStatus, chatResponsesBody, chatResponsesType =
            postBytes
                client
                (baseUrl + "/chat/completions")
                (Encoding.UTF8.GetBytes """{"model":"mock-responses-only","messages":[{"role":"user","content":"hello"}],"stream":true}""")

        let chatResponsesDone, chatResponsesText = chatSseSummary chatResponsesBody
        let chatResponsesCapture =
            match readCapturedByPath "/responses" captureDirectory with
            | None -> false, "no captured /responses request"
            | Some(body, headers, _) ->
                try
                    use actual = JsonDocument.Parse body
                    let rootElement = actual.RootElement
                    let input = rootElement.GetProperty("input")
                    let shaped =
                        rootElement.GetProperty("model").GetString() = "mock-responses-only"
                        && rootElement.GetProperty("store").GetBoolean() = false
                        && rootElement.GetProperty("stream").GetBoolean()
                        && input.GetArrayLength() = 1
                        && Map.tryFind "x-initiator" headers = Some "user"
                    shaped,
                    sprintf
                        "model %s, store %b, input %d, x-initiator %A"
                        (rootElement.GetProperty("model").GetString())
                        (rootElement.GetProperty("store").GetBoolean())
                        (input.GetArrayLength())
                        (Map.tryFind "x-initiator" headers)
                with ex -> false, ex.Message
        addResult
            "cross-wire-chat-responses"
            (chatResponsesStatus = 200
             && chatResponsesType = "text/event-stream"
             && chatResponsesDone
             && chatResponsesText.Contains("Calling the tool.", StringComparison.Ordinal)
             && fst chatResponsesCapture)
            (sprintf
                "status %d, type %s, done %b, text %s, upstream %b (%s)"
                chatResponsesStatus
                chatResponsesType
                chatResponsesDone
                (truncateText chatResponsesText)
                (fst chatResponsesCapture)
                (snd chatResponsesCapture))

        let chatMessagesStatus, chatMessagesBody, chatMessagesType =
            postBytes
                client
                (baseUrl + "/chat/completions")
                (Encoding.UTF8.GetBytes """{"model":"claude-sonnet-4.5","messages":[{"role":"user","content":"hello"}],"max_completion_tokens":128,"stream":true}""")

        let chatMessagesDone, chatMessagesText = chatSseSummary chatMessagesBody
        let chatMessagesCapture =
            match readCapturedByPath "/v1/messages" captureDirectory with
            | None -> false, "no captured /v1/messages request"
            | Some(body, headers, names) ->
                try
                    use actual = JsonDocument.Parse body
                    let rootElement = actual.RootElement
                    let shaped =
                        rootElement.GetProperty("model").GetString() = "claude-sonnet-4.5"
                        && rootElement.GetProperty("max_tokens").GetInt32() = 128
                        && rootElement.GetProperty("stream").GetBoolean()
                        && Map.tryFind "x-initiator" headers = Some "agent"
                        && not (Set.contains "anthropic-version" names)
                    shaped,
                    sprintf
                        "model %s, max_tokens %s, x-initiator %A"
                        (rootElement.GetProperty("model").GetString())
                        (rootElement.GetProperty("max_tokens").GetRawText())
                        (Map.tryFind "x-initiator" headers)
                with ex -> false, ex.Message
        addResult
            "cross-wire-chat-messages"
            (chatMessagesStatus = 200
             && chatMessagesType = "text/event-stream"
             && chatMessagesDone
             && chatMessagesText.Length > 0
             && fst chatMessagesCapture)
            (sprintf
                "status %d, type %s, done %b, text %s, upstream %b (%s)"
                chatMessagesStatus
                chatMessagesType
                chatMessagesDone
                (truncateText chatMessagesText)
                (fst chatMessagesCapture)
                (snd chatMessagesCapture))

        let responsesMessagesStatus, responsesMessagesBody, responsesMessagesType =
            postBytes
                client
                (baseUrl + "/responses")
                (Encoding.UTF8.GetBytes """{"model":"claude-sonnet-4.5","store":false,"input":[{"type":"message","role":"user","content":"hello"}],"max_output_tokens":128,"stream":true}""")

        let responsesMessagesEvents =
            try
                use stream = new MemoryStream(responsesMessagesBody, writable = false)
                SseParser.Create(stream).Enumerate()
                |> Seq.map (fun item -> item.EventType)
                |> Seq.toArray
            with _ -> [||]
        let responsesMessagesCapture =
            match readCapturedByPath "/v1/messages" captureDirectory with
            | None -> false, "no captured /v1/messages request"
            | Some(body, headers, _) ->
                try
                    use actual = JsonDocument.Parse body
                    let rootElement = actual.RootElement
                    let shaped =
                        rootElement.GetProperty("model").GetString() = "claude-sonnet-4.5"
                        && rootElement.GetProperty("max_tokens").GetInt32() = 128
                        && rootElement.GetProperty("stream").GetBoolean()
                        && Map.tryFind "x-initiator" headers = Some "agent"
                    shaped,
                    sprintf
                        "model %s, max_tokens %s, x-initiator %A"
                        (rootElement.GetProperty("model").GetString())
                        (rootElement.GetProperty("max_tokens").GetRawText())
                        (Map.tryFind "x-initiator" headers)
                with ex -> false, ex.Message
        let responsesMessagesEventsOk =
            Array.contains "response.created" responsesMessagesEvents
            && Array.contains "response.completed" responsesMessagesEvents
        addResult
            "cross-wire-responses-messages"
            (responsesMessagesStatus = 200
             && responsesMessagesType = "text/event-stream"
             && responsesMessagesEventsOk
             && fst responsesMessagesCapture)
            (sprintf
                "status %d, type %s, events %d (%b), upstream %b (%s)"
                responsesMessagesStatus
                responsesMessagesType
                responsesMessagesEvents.Length
                responsesMessagesEventsOk
                (fst responsesMessagesCapture)
                (snd responsesMessagesCapture))

    let runResponsesChatBridgeCase
        (root: string)
        (client: HttpClient)
        (ghcpPort: int)
        (captureDirectory: string)
        (addResult: string -> bool -> string -> unit)
        : unit =
        let baseUrl = sprintf "http://127.0.0.1:%d" ghcpPort
        let request = Encoding.UTF8.GetBytes """{"model":"claude-haiku-4.5","store":false,"input":[{"type":"message","role":"user","content":"hello"}],"stream":true}"""
        let status, body, mediaType = postBytes client (baseUrl + "/responses") request

        let eventsOk, eventsDetail, deltasText =
            try
                use stream = new MemoryStream(body, writable = false)
                let events = SseParser.Create(stream).Enumerate() |> Seq.toArray
                let names = events |> Array.map (fun item -> item.EventType)
                let expectedNames =
                    Array.concat
                        [ [| "response.created"; "response.in_progress"; "response.output_item.added"; "response.content_part.added" |]
                          Array.create 200 "response.output_text.delta"
                          [| "response.output_text.done"; "response.content_part.done"; "response.output_item.done"; "response.completed" |] ]
                let sequenceOk =
                    events
                    |> Array.mapi (fun index item ->
                        try
                            use document = JsonDocument.Parse item.Data
                            document.RootElement.GetProperty("sequence_number").GetInt32() = index
                        with _ -> false)
                    |> Array.forall id
                let deltaText =
                    events
                    |> Array.filter (fun item -> item.EventType = "response.output_text.delta")
                    |> Array.map (fun item ->
                        use document = JsonDocument.Parse item.Data
                        document.RootElement.GetProperty("delta").GetString())
                    |> String.concat ""
                let completedOk =
                    try
                        let last = events[events.Length - 1]
                        use document = JsonDocument.Parse last.Data
                        let response = document.RootElement.GetProperty("response")
                        let output = response.GetProperty("output")[0]
                        let content = output.GetProperty("content")[0]
                        response.GetProperty("status").GetString() = "completed"
                        && output.GetProperty("status").GetString() = "completed"
                        && content.GetProperty("text").GetString() = deltaText
                        && deltaText.Length > 0
                    with _ -> false
                names = expectedNames && sequenceOk && completedOk,
                sprintf "events %d, names %b, sequence %b, completed %b" names.Length (names = expectedNames) sequenceOk completedOk,
                deltaText
            with ex -> false, ex.Message, ""

        let upstreamOk, upstreamDetail =
            match readCapturedByPath "/chat/completions" captureDirectory with
            | None -> false, "no captured /chat/completions request"
            | Some(captured, _, _) ->
                try
                    use actual = JsonDocument.Parse captured
                    let rootElement = actual.RootElement
                    let tools = rootElement.GetProperty("tools")
                    let streamOptions = rootElement.GetProperty("stream_options")
                    let messages = rootElement.GetProperty("messages")
                    let shaped =
                        rootElement.GetProperty("model").GetString() = "claude-haiku-4.5"
                        && rootElement.GetProperty("stream").GetBoolean()
                        && rootElement.GetProperty("max_completion_tokens").GetInt32() = 32000
                        && tools.ValueKind = JsonValueKind.Array
                        && tools.GetArrayLength() = 0
                        && streamOptions.GetProperty("include_usage").GetBoolean()
                        && messages.GetArrayLength() = 1
                        && messages[0].GetProperty("role").GetString() = "user"
                        && messages[0].GetProperty("content").GetString() = "hello"
                    shaped,
                    sprintf
                        "model %s, stream %b, max_completion_tokens %s, tools %d, include_usage %b"
                        (rootElement.GetProperty("model").GetString())
                        (rootElement.GetProperty("stream").GetBoolean())
                        (rootElement.GetProperty("max_completion_tokens").GetRawText())
                        (tools.GetArrayLength())
                        (streamOptions.GetProperty("include_usage").GetBoolean())
                with ex ->
                    false, sprintf "invalid captured Chat JSON (%s)" (ex.GetType().Name)

        addResult
            "responses-chat-bridge"
            (status = 200 && mediaType = "text/event-stream" && eventsOk && upstreamOk && deltasText.Length > 0)
            (sprintf "status %d, type %s, %s, upstream %b" status mediaType eventsDetail upstreamOk)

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

    let private checkTranslatedMessagesResponses
        (root: string)
        (client: HttpClient)
        url
        captureDirectory
        addResult
        =
        let expectedPath = SmokeSupport.scenePath root "s6" "client.messages.sse"
        let upstreamPath = SmokeSupport.scenePath root "s6" "upstream.responses.json"
        let requestTemplate = File.ReadAllText(SmokeSupport.scenePath root "s6" "request.json")

        // The scenario's own request, with only the model swapped: the captured body must then be the
        // oracle's translated payload, not merely a shape the translator happens to produce.
        let scenarioRequest (model: string) : byte[] =
            let node = JsonNode.Parse requestTemplate
            node.["model"] <- JsonValue.Create model
            Encoding.UTF8.GetBytes(node.ToJsonString())

        for model, caseName in
            [ "mock-responses-only", "messages-responses-only-translated"
              "mock-chat-responses", "messages-chat-responses-translated" ] do
            let status, body, mediaType = postBytes client url (scenarioRequest model)
            let captured = readCapturedByPath "/responses" captureDirectory

            let upstreamOk, upstreamDetail =
                match captured with
                | None -> false, "no captured /responses request"
                | Some(capturedBody, _, _) ->
                    try
                        use actual = JsonDocument.Parse capturedBody
                        use expected = JsonDocument.Parse(File.ReadAllBytes upstreamPath)
                        let root = actual.RootElement
                        // The model is the one field the two smoke rows legitimately differ on; every
                        // other field must be byte-equal to the scenario's oracle body.
                        let modelOk = root.GetProperty("model").GetString() = model
                        let shaped = sameBodyIgnoringModel root expected.RootElement
                        modelOk && shaped, sprintf "model %b, oracle body %b" modelOk shaped
                    with ex ->
                        false, sprintf "invalid captured Responses JSON (%s)" (ex.GetType().Name)

            let eventsMatch =
                try
                    use actual = new MemoryStream(body, writable = false)
                    use expected = File.OpenRead expectedPath
                    sseEventsEqual actual expected
                with _ -> false

            addResult
                caseName
                (status = 200 && mediaType = "text/event-stream" && eventsMatch && upstreamOk)
                (sprintf "status %d, type %s, events %b, upstream %b" status mediaType eventsMatch upstreamOk)
            addResult
                (caseName + "-upstream-body")
                upstreamOk
                upstreamDetail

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
        checkTranslatedMessagesResponses root client url captureDirectory addResult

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
