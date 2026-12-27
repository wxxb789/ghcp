namespace Ghcp.Harness

module SmokeObservability =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json
    open SmokeSupport

    type private HttpReply =
        { Status: int
          Body: byte[]
          MediaType: string
          Headers: Dictionary<string, string> }

    let private send
        (client: HttpClient)
        (url: string)
        (method: HttpMethod)
        (path: string)
        (body: string option)
        (headers: (string * string) list)
        : HttpReply =
        use request = new HttpRequestMessage(method, url + path)

        for name, value in headers do
            if String.Equals(name, "Host", StringComparison.OrdinalIgnoreCase) then
                request.Headers.Host <- value
            else
                request.Headers.TryAddWithoutValidation(name, value) |> ignore

        match body with
        | Some text ->
            let content = new StringContent(text, Encoding.UTF8, "application/json")
            request.Content <- content
        | None -> ()

        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        let headersMap = Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)

        for pair in response.Headers do
            headersMap[pair.Key] <- String.concat "," pair.Value

        for pair in response.Content.Headers do
            headersMap[pair.Key] <- String.concat "," pair.Value

        { Status = int response.StatusCode
          Body = bytes
          MediaType =
            if isNull response.Content.Headers.ContentType then ""
            else defaultArg (Option.ofObj response.Content.Headers.ContentType.MediaType) ""
          Headers = headersMap }

    let private header (reply: HttpReply) (name: string) : string =
        match reply.Headers.TryGetValue name with
        | true, value -> value
        | _ -> ""

    let private bodyText (reply: HttpReply) : string = Encoding.UTF8.GetString reply.Body

    let private requireStatus (reply: HttpReply) (expected: int) (label: string) =
        require (reply.Status = expected)
            (sprintf "%s: expected %d, got %d: %s" label expected reply.Status (truncate reply.Body))

    let private requireBaseHeaders (reply: HttpReply) (label: string) =
        let expected =
            [ "cache-control", "no-store"
              "cross-origin-resource-policy", "same-origin"
              "referrer-policy", "no-referrer"
              "x-content-type-options", "nosniff"
              "x-frame-options", "DENY" ]

        for name, value in expected do
            require (header reply name = value)
                (sprintf "%s: %s was %A, expected %A" label name (header reply name) value)

    let private tryProperty (element: JsonElement) (name: string) : JsonElement option =
        let mutable value = Unchecked.defaultof<JsonElement>

        if element.TryGetProperty(name, &value) then
            Some value
        else
            None

    let rec private forbidJson (element: JsonElement) (values: string list) (label: string) =
        match element.ValueKind with
        | JsonValueKind.String ->
            let text = element.GetString()
            for value in values do
                require (not (String.Equals(text, value, StringComparison.Ordinal)))
                    (sprintf "%s leaked %s" label value)
        | JsonValueKind.Object ->
            for property in element.EnumerateObject() do
                forbidJson property.Value values label
        | JsonValueKind.Array ->
            for item in element.EnumerateArray() do
                forbidJson item values label
        | _ -> ()

    let private sendJsonPost (client: HttpClient) (url: string) (path: string) (body: string) (headers: (string * string) list) =
        send client url HttpMethod.Post path (Some body) headers

    let private checkRequestActivity root ghcpExecutable mockExecutable =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0016a-activity-")

        try
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture []

            try
                let port, proxy = startGhcp root ghcpExecutable mockPort

                withChild proxy (fun _ ->
                    use client = createClient ()
                    client.Timeout <- timeout
                    let url = localUrl port
                    let s1 = File.ReadAllText(scenePath root "s1" "request.json")
                    let chat = sendJsonPost client url "/chat/completions" s1 []
                    requireStatus chat 200 "S1 chat"
                    let chatRid = header chat "x-request-id"
                    require (not (String.IsNullOrEmpty chatRid)) "S1 chat has no x-request-id"
                    let parsedChatRid, _ = Guid.TryParse chatRid
                    require parsedChatRid (sprintf "S1 x-request-id is not a UUID: %A" chatRid)
                    let malformed =
                        sendJsonPost client url "/chat/completions" "{bad" [ ("x-request-id", "caller-0016a") ]
                    requireStatus malformed 400 "malformed chat"
                    require (header malformed "x-request-id" = "caller-0016a")
                        (sprintf "caller x-request-id not preserved: %A" (header malformed "x-request-id"))
                    let responses =
                        sendJsonPost client url "/v1/responses" """{"model":"gpt-4.1","input":"hello"}""" []
                    requireStatus responses 200 "responses request"
                    let responsesRid = header responses "x-request-id"
                    require (not (String.IsNullOrEmpty responsesRid)) "responses has no x-request-id"
                    let parsedResponsesRid, _ = Guid.TryParse responsesRid
                    require parsedResponsesRid (sprintf "responses x-request-id is not a UUID: %A" responsesRid)
                    let requests = send client url HttpMethod.Get "/dashboard/api/requests" None []
                    requireStatus requests 200 "dashboard requests"
                    requireBaseHeaders requests "dashboard requests"
                    let requestsText = bodyText requests
                    let forbidden =
                        [ "mock-github-token"; "mock-copilot-token"; "You are a concise assistant"; "SECRET_PROMPT_0016a" ]
                    use requestsDoc = JsonDocument.Parse requestsText
                    let requestsRoot = requestsDoc.RootElement
                    forbidJson requestsRoot forbidden "dashboard requests"
                    require (requestsRoot.GetProperty("schemaVersion").GetInt32() = 1) "requests schemaVersion"
                    require (requestsRoot.GetProperty("capacity").GetInt32() = 256) "requests capacity is not 256"
                    let recent = requestsRoot.GetProperty("recent")
                    let mutable hasCompleted = false
                    let mutable hasFailed = false
                    let mutable failedSummary = ""
                    for entry in recent.EnumerateArray() do
                        let state = entry.GetProperty("state").GetString()
                        if state = "completed" then hasCompleted <- true
                        if state = "failed" then
                            hasFailed <- true
                            failedSummary <- defaultArg (Option.ofObj (entry.GetProperty("errorSummary").GetString())) ""
                    require hasCompleted "dashboard requests has no completed entry"
                    require hasFailed "dashboard requests has no failed entry"
                    require (failedSummary = "Request validation failed")
                        (sprintf "failed error summary was %A" failedSummary)
                    for path in [ "/dashboard/api/overview"; "/dashboard/api/requests"; "/dashboard/api/models"; "/dashboard/api/behavior" ] do
                        let reply = send client url HttpMethod.Get path None []
                        requireStatus reply 200 path
                        requireBaseHeaders reply path
                        let text = bodyText reply
                        use document = JsonDocument.Parse text
                        forbidJson document.RootElement forbidden path
                        require (document.RootElement.GetProperty("schemaVersion").GetInt32() = 1)
                            (sprintf "%s schemaVersion" path)
                    "S1/malformed/responses recorded; x-request-id generated/caller preserved; requests 256 with completed+failed; all monitor routes 200 schemaVersion 1 with base headers")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let private checkCorsAndGuard root ghcpExecutable mockExecutable =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0016a-cors-")

        try
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture []

            try
                let port, proxy = startGhcp root ghcpExecutable mockPort

                withChild proxy (fun _ ->
                    use client = createClient ()
                    client.Timeout <- timeout
                    let url = localUrl port
                    let loopbackOrigin = "http://localhost:3000"
                    let preflight =
                        send client url HttpMethod.Options "/v1/messages" None
                            [ "Origin", loopbackOrigin; "Access-Control-Request-Method", "POST" ]
                    requireStatus preflight 204 "loopback preflight"
                    require (header preflight "access-control-allow-origin" = loopbackOrigin)
                        (sprintf "preflight ACAO %A" (header preflight "access-control-allow-origin"))
                    require (String.IsNullOrEmpty (header preflight "access-control-allow-credentials"))
                        "preflight granted credentials"
                    require (header preflight "access-control-max-age" = "600") "preflight max-age"
                    require (header preflight "vary" = "Origin,Access-Control-Request-Method,Access-Control-Request-Headers")
                        (sprintf "preflight Vary %A" (header preflight "vary"))
                    let foreign =
                        send client url HttpMethod.Options "/v1/messages" None
                            [ "Origin", "https://evil.example"; "Access-Control-Request-Method", "POST" ]
                    requireStatus foreign 204 "foreign preflight"
                    require (String.IsNullOrEmpty (header foreign "access-control-allow-origin"))
                        "foreign preflight got ACAO"
                    let dashboardPreflight =
                        send client url HttpMethod.Options "/dashboard" None
                            [ "Origin", loopbackOrigin; "Access-Control-Request-Method", "POST" ]
                    require (dashboardPreflight.Status <> 204) (sprintf "dashboard preflight status %d" dashboardPreflight.Status)
                    require (String.IsNullOrEmpty (header dashboardPreflight "access-control-allow-origin"))
                        "dashboard preflight got ACAO"
                    let forbiddenBody =
                        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}"""
                    let crossOrigin =
                        send client url HttpMethod.Get "/dashboard/api/overview" None
                            [ ("Origin", "https://evil.example") ]
                    requireStatus crossOrigin 403 "cross-origin overview"
                    require (bodyText crossOrigin = forbiddenBody)
                        (sprintf "cross-origin body %s" (truncate crossOrigin.Body))
                    require (crossOrigin.MediaType = "application/json") "cross-origin media type"
                    requireBaseHeaders crossOrigin "cross-origin overview"
                    let zeroHost =
                        send client url HttpMethod.Get "/dashboard/api/overview" None
                            [ ("Host", sprintf "0.0.0.0:%d" port) ]
                    requireStatus zeroHost 403 "0.0.0.0 overview"
                    require (bodyText zeroHost = forbiddenBody) (sprintf "0.0.0.0 body %s" (truncate zeroHost.Body))
                    let overview = send client url HttpMethod.Get "/dashboard/api/overview" None []
                    requireStatus overview 200 "overview"
                    requireBaseHeaders overview "overview"
                    let requests = send client url HttpMethod.Get "/dashboard/api/requests" None []
                    requireStatus requests 200 "requests after overview"
                    use document = JsonDocument.Parse(bodyText requests)
                    require (document.RootElement.GetProperty("recent").GetArrayLength() = 0)
                        "dashboard polling was recorded in requests recent"
                    "loopback preflight 204+ACAO+max-age+Vary; foreign preflight 204 without ACAO; dashboard preflight not permissive; cross-origin 403 exact body+base headers; Host 0.0.0.0 403; dashboard polling absent from recent")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let private checkRedactionAndProjections root ghcpExecutable mockExecutable =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0016a-routed-")

        try
            let home = Path.Combine(scratch.FullName, "home")
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture [ "--device-script"; "token" ]

            try
                let mockUrl = localUrl mockPort
                let baseEnv =
                    [ "GHCP_HOME", Some home
                      "GHCP_GITHUB_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_API_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_TOKEN", None
                      "GHCP_USE_ENV_PROXY", None
                      "NO_COLOR", Some "1"
                      yield! editorOffEnv
                      yield! clearedProxyEnv ]

                for account in [ "a"; "b" ] do
                    let authRun =
                        Proc.runCapture root baseEnv (Some(TimeSpan.FromSeconds 30.0))
                            (Proc.publishedExecutable root ghcpExecutable) [ "auth"; "--account"; account ]
                    require (authRun.ExitCode = 0)
                        (sprintf "ghcp auth --account %s exited %d: %s" account authRun.ExitCode
                            (truncate (Encoding.UTF8.GetBytes authRun.Stderr)))

                require (File.Exists(Path.Combine(home, "credentials.json"))) "auth did not write credentials.json"
                writeConfig home """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b"}}}""" false
                let args = [ "--github-api-base-url"; mockUrl; "--github-base-url"; mockUrl ]

                let detail =
                    withObservedGhcp root ghcpExecutable baseEnv args false (fun port child stdout stderr ->
                        let ready = Proc.waitForTcpUntilStopped "127.0.0.1" port timeout (fun () -> child.Process.HasExited)
                        if not ready then
                            let exited = child.Process.HasExited
                            let code = if exited then child.Process.ExitCode else 0
                            failwithf "ghcp did not listen on %d (exited %b code %d; stderr %A; stdout %A)"
                                port exited code (stderr.ToArray()) (stdout.ToArray())
                        use client = createClient ()
                        client.Timeout <- timeout
                        let url = localUrl port
                        let responses = ResizeArray<JsonElement>()
                        let models =
                            send client url HttpMethod.Get "/dashboard/api/models" None [ ("Host", "a.localhost") ]
                        requireStatus models 200 "models a"
                        requireBaseHeaders models "models a"
                        let modelsText = bodyText models
                        use modelsDoc = JsonDocument.Parse modelsText
                        let modelsRoot = modelsDoc.RootElement
                        responses.Add(modelsRoot.Clone())
                        require (modelsRoot.GetProperty("target").GetProperty("name").GetString() = "a")
                            "models target is not a"
                        let targets = modelsRoot.GetProperty("targets")
                        require (targets.GetArrayLength() = 2) "models targets length"
                        require (targets[0].GetProperty("name").GetString() = "a") "targets not sorted a first"
                        require (targets[1].GetProperty("name").GetString() = "b") "targets not sorted b second"
                        require (targets[1].GetProperty("hostname").GetString() = "b.localhost") "targets b hostname"
                        let projected = modelsRoot.GetProperty("models")
                        require (projected.GetArrayLength() > 0) "models projection empty"
                        let first = projected[0]
                        require (not (String.IsNullOrEmpty(first.GetProperty("id").GetString()))) "model id"
                        require ((tryProperty first "effective").IsSome) "model projection missing effective"
                        require ((tryProperty first "upstream").IsSome) "model projection missing upstream"
                        let selected =
                            send client url HttpMethod.Get "/dashboard/api/models?target=b" None [ ("Host", "a.localhost") ]
                        requireStatus selected 200 "models target b"
                        let selectedText = bodyText selected
                        use selectedDoc = JsonDocument.Parse selectedText
                        let selectedRoot = selectedDoc.RootElement
                        responses.Add(selectedRoot.Clone())
                        require (selectedRoot.GetProperty("target").GetProperty("name").GetString() = "b")
                            "models?target=b did not select b"
                        require (not (selectedRoot.GetProperty("target").GetProperty("current").GetBoolean()))
                            "models?target=b current true"
                        let behavior =
                            send client url HttpMethod.Get "/dashboard/api/behavior" None [ ("Host", "a.localhost") ]
                        requireStatus behavior 200 "behavior"
                        requireBaseHeaders behavior "behavior"
                        let behaviorText = bodyText behavior
                        use behaviorDoc = JsonDocument.Parse behaviorText
                        let behaviorRoot = behaviorDoc.RootElement
                        responses.Add(behaviorRoot.Clone())
                        let effects = behaviorRoot.GetProperty("effects")
                        require (effects.GetArrayLength() = 35)
                            (sprintf "behavior effects count %d" (effects.GetArrayLength()))
                        require (effects[0].GetProperty("id").GetString() = "model.auto_correct") "effects first"
                        require (effects[34].GetProperty("id").GetString() = "recovery.budget_exhausted") "effects last"
                        let routing = behaviorRoot.GetProperty("modelRouting")
                        require (routing.GetProperty("autoCorrect").GetProperty("enabled").GetBoolean()) "autoCorrect disabled"
                        require (not (routing.GetProperty("compact").GetProperty("enabled").GetBoolean())) "compact enabled"
                        let strategies = behaviorRoot.GetProperty("strategies")
                        let strategiesOf (name: string) =
                            strategies.GetProperty(name).EnumerateArray() |> Seq.map (fun item -> item.GetString()) |> Seq.toList
                        require (strategiesOf "messages" = [ "native-messages"; "responses-api"; "chat-completions" ]) "messages strategies"
                        require (strategiesOf "responses" = [ "responses-passthrough"; "responses-chat-completions" ]) "responses strategies"
                        require (strategiesOf "chatCompletions" = [ "chat-completions" ]) "chat strategies"
                        let publicModels =
                            send client url HttpMethod.Get "/models" None [ ("Host", "a.localhost") ]
                        requireStatus publicModels 200 "public models"
                        let publicText = bodyText publicModels
                        use publicDoc = JsonDocument.Parse publicText
                        responses.Add(publicDoc.RootElement.Clone())
                        for model in publicDoc.RootElement.GetProperty("data").EnumerateArray() do
                            require ((tryProperty model "effective").IsNone) "public /models exposes effective"
                            require ((tryProperty model "upstream").IsNone) "public /models exposes upstream"
                        let forbidden =
                            [ "ghu_FAKE_device_flow_0001"; "mock-copilot-token"; "SECRET_PROMPT_0016a"
                              "You are a concise assistant" ]
                        for root in responses do
                            forbidJson root forbidden "dashboard response"
                        let stderrLines = stderr |> Seq.filter (fun line -> line.Length > 0) |> Seq.toList
                        require stderrLines.IsEmpty (sprintf "ghcp stderr was not empty: %A" stderrLines)
                        "routed a/b auth; models target a/targets sorted/model projection fields; target=b selects b; behavior 35 catalogue entries with strategies/defaults; public /models has no dashboard-only keys; no token/prompt in responses or stderr")

                detail
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        recordCase results "Goal 0016a request activity and dashboard monitor API" (fun () ->
            checkRequestActivity root ghcpExecutable mockExecutable)
        recordCase results "Goal 0016a CORS correlation and dashboard guard" (fun () ->
            checkCorsAndGuard root ghcpExecutable mockExecutable)
        recordCase results "Goal 0016a dashboard redaction and projections" (fun () ->
            checkRedactionAndProjections root ghcpExecutable mockExecutable)
        ()
