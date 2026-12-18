namespace Ghcp.Harness

module SmokeChat =

    open System
    open System.IO
    open System.Net.Http
    open System.Net.Http.Headers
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

    let private postBytes (client: HttpClient) (url: string) (body: byte[]) : int * byte[] * string =
        use content = new ByteArrayContent(body)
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

    let private getBytes (client: HttpClient) (url: string) : int * byte[] =
        use response = client.GetAsync(url: string).GetAwaiter().GetResult()
        int response.StatusCode, response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()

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
