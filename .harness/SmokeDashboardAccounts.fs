namespace Ghcp.Harness

module SmokeDashboardAccounts =

    open System
    open System.Collections.Concurrent
    open System.Collections.Generic
    open System.Diagnostics
    open System.IO
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Text
    open System.Text.Json
    open SmokeSupport

    type private Reply =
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
        (contentType: string option)
        (headers: (string * string) list)
        : Reply =
        use request = new HttpRequestMessage(method, url + path)

        for name, value in headers do
            if String.Equals(name, "Host", StringComparison.OrdinalIgnoreCase) then
                request.Headers.Host <- value
            else
                request.Headers.TryAddWithoutValidation(name, value) |> ignore

        match body with
        | Some text ->
            let content = new ByteArrayContent(Encoding.UTF8.GetBytes text)
            match contentType with
            | Some mediaType -> content.Headers.ContentType <- MediaTypeHeaderValue.Parse(mediaType)
            | None -> ()
            request.Content <- content
        | None -> ()

        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        let map = Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)

        for pair in response.Headers do
            map[pair.Key] <- String.concat "," pair.Value

        for pair in response.Content.Headers do
            map[pair.Key] <- String.concat "," pair.Value

        { Status = int response.StatusCode
          Body = bytes
          MediaType =
            if isNull response.Content.Headers.ContentType then ""
            else defaultArg (Option.ofObj response.Content.Headers.ContentType.MediaType) ""
          Headers = map }

    let private header (reply: Reply) (name: string) : string =
        match reply.Headers.TryGetValue name with
        | true, value -> value
        | _ -> ""

    let private bodyText (reply: Reply) = Encoding.UTF8.GetString reply.Body

    let private requireStatus (reply: Reply) (expected: int) (label: string) =
        require (reply.Status = expected)
            (sprintf "%s: expected %d, got %d: %s" label expected reply.Status (truncate reply.Body))

    let private requireBaseHeaders (reply: Reply) (label: string) =
        for name, value in
            [ "cache-control", "no-store"
              "cross-origin-resource-policy", "same-origin"
              "referrer-policy", "no-referrer"
              "x-content-type-options", "nosniff"
              "x-frame-options", "DENY" ] do
            require (header reply name = value)
                (sprintf "%s: %s was %A, expected %A" label name (header reply name) value)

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

    let private authAccounts root ghcpExecutable env home (accounts: string list) =
        for account in accounts do
            let run =
                Proc.runCapture root env (Some(TimeSpan.FromSeconds 30.0))
                    (Proc.publishedExecutable root ghcpExecutable) [ "auth"; "--account"; account ]
            require (run.ExitCode = 0)
                (sprintf "ghcp auth --account %s exited %d: %s" account run.ExitCode
                    (truncate (Encoding.UTF8.GetBytes run.Stderr)))

        require (File.Exists(Path.Combine(home, "credentials.json"))) "auth did not write credentials.json"

    let private waitReady
        (port: int)
        (child: Proc.ChildProcess)
        (stdout: ConcurrentQueue<string>)
        (stderr: ConcurrentQueue<string>) =
        let ready = Proc.waitForTcpUntilStopped "127.0.0.1" port timeout (fun () -> child.Process.HasExited)
        if not ready then
            let exited = child.Process.HasExited
            let code = if exited then child.Process.ExitCode else 0
            failwithf "ghcp did not listen on %d (exited %b code %d; stderr %A; stdout %A)"
                port exited code (stderr.ToArray()) (stdout.ToArray())

    let private checkAccountApiMutations root ghcpExecutable mockExecutable =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0016b-api-")

        try
            let home = Path.Combine(scratch.FullName, "home")
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture [ "--device-script"; "token" ]

            try
                let mockUrl = localUrl mockPort
                let env =
                    [ "GHCP_HOME", Some home
                      "GHCP_GITHUB_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_API_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_TOKEN", None
                      "GHCP_USE_ENV_PROXY", None
                      "NO_COLOR", Some "1"
                      yield! editorOffEnv
                      yield! clearedProxyEnv ]
                authAccounts root ghcpExecutable env home [ "a"; "b" ]
                writeConfig home """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b"}}}""" false
                let args = [ "--github-api-base-url"; mockUrl; "--github-base-url"; mockUrl ]

                withObservedGhcp root ghcpExecutable env args false (fun port child stdout stderr ->
                    waitReady port child stdout stderr
                    use client = createClient ()
                    client.Timeout <- timeout
                    let url = localUrl port
                    let baseHeaders = [ ("Host", "localhost") ]
                    let forbidden =
                        [ "ghu_FAKE_device_flow_0001"; "mock-device-code-0001"; "mock-copilot-token-0001"
                          "You are a concise assistant" ]
                    let accounts = send client url HttpMethod.Get "/dashboard/api/accounts" None None baseHeaders
                    requireStatus accounts 200 "accounts"
                    requireBaseHeaders accounts "accounts"
                    let rid = header accounts "x-request-id"
                    let parsedRid, _ = Guid.TryParse rid
                    require parsedRid (sprintf "accounts x-request-id is not a UUID: %A" rid)
                    use accountsDoc = JsonDocument.Parse(bodyText accounts)
                    let accountsRoot = accountsDoc.RootElement
                    forbidJson accountsRoot forbidden "accounts"
                    require (accountsRoot.GetProperty("schemaVersion").GetInt32() = 1) "accounts schemaVersion"
                    require (accountsRoot.GetProperty("baseHostname").GetString() = "localhost") "baseHostname"
                    require (accountsRoot.GetProperty("defaultAccount").GetString() = "a") "defaultAccount"
                    require (accountsRoot.GetProperty("routingEnabled").GetBoolean()) "routingEnabled"
                    let rows = accountsRoot.GetProperty("accounts")
                    require (rows.GetArrayLength() = 2) "accounts length"
                    require (rows[0].GetProperty("name").GetString() = "a" && rows[0].GetProperty("isDefault").GetBoolean())
                        "accounts[0] not a default"
                    require (rows[1].GetProperty("name").GetString() = "b") "accounts[1] not b"
                    let switched =
                        send client url HttpMethod.Post "/dashboard/api/accounts/default"
                            (Some """{"accountName":"b"}""") (Some "application/json") baseHeaders
                    requireStatus switched 200 "set default"
                    requireBaseHeaders switched "set default"
                    use switchedDoc = JsonDocument.Parse(bodyText switched)
                    let switchedRoot = switchedDoc.RootElement
                    forbidJson switchedRoot forbidden "set default"
                    require (switchedRoot.GetProperty("defaultAccount").GetString() = "b") "set default response"
                    require (switchedRoot.GetProperty("baseHostname").GetString() = "localhost") "set default baseHostname"
                    require (switchedRoot.GetProperty("routingEnabled").GetBoolean()) "set default routingEnabled"
                    let modelsFor host =
                        let reply = send client url HttpMethod.Get "/dashboard/api/models" None None [ ("Host", host) ]
                        requireStatus reply 200 (sprintf "models %s" host)
                        let text = bodyText reply
                        use document = JsonDocument.Parse text
                        forbidJson document.RootElement forbidden (sprintf "models %s" host)
                        document.RootElement.GetProperty("target").GetProperty("name").GetString()
                    require (modelsFor "localhost" = "b") "base host did not serve new default b"
                    require (modelsFor "a.localhost" = "a") "dedicated a host did not serve a"
                    require (modelsFor "b.localhost" = "b") "dedicated b host did not serve b"
                    let removed = send client url HttpMethod.Delete "/dashboard/api/accounts/a" None None baseHeaders
                    requireStatus removed 200 "delete a"
                    requireBaseHeaders removed "delete a"
                    use removedDoc = JsonDocument.Parse(bodyText removed)
                    require (removedDoc.RootElement.GetProperty("defaultAccount").GetString() = "b") "delete response default"
                    require (removedDoc.RootElement.GetProperty("routingEnabled").GetBoolean()) "delete response routingEnabled"
                    let gone = send client url HttpMethod.Get "/dashboard/api/models" None None [ ("Host", "a.localhost") ]
                    requireStatus gone 421 "deleted dedicated host"
                    use credentialsDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "credentials.json")))
                    let mutable accountsNode = Unchecked.defaultof<JsonElement>
                    require (credentialsDoc.RootElement.TryGetProperty("accounts", &accountsNode) && accountsNode.ValueKind = JsonValueKind.Object)
                        "credentials.json has no accounts object"
                    let mutable accountEntry = Unchecked.defaultof<JsonElement>
                    require (not (accountsNode.TryGetProperty("a", &accountEntry))) "credentials.json still holds a"
                    let bootstrap =
                        send client url HttpMethod.Post "/dashboard/api/accounts/bootstrap"
                            (Some """{"hostname":"x.localhost"}""") (Some "application/json") baseHeaders
                    requireStatus bootstrap 409 "bootstrap on routed process"
                    let bootstrapBody = bodyText bootstrap
                    require (bootstrapBody = """{"error":{"message":"Named-account routing is already enabled.","type":"invalid_request_error"}}""")
                        (sprintf "bootstrap 409 body %s" (truncate bootstrap.Body))
                    let crossOrigin =
                        send client url HttpMethod.Post "/dashboard/api/accounts/default"
                            (Some """{"accountName":"a"}""") (Some "application/json")
                            (baseHeaders @ [ ("Origin", "https://evil.example") ])
                    requireStatus crossOrigin 403 "cross-origin mutation"
                    requireBaseHeaders crossOrigin "cross-origin mutation"
                    let nonJson =
                        send client url HttpMethod.Post "/dashboard/api/accounts"
                            (Some """{"accountName":"c","hostname":"c.localhost"}""") (Some "text/plain") baseHeaders
                    requireStatus nonJson 403 "non-JSON mutation"
                    requireBaseHeaders nonJson "non-JSON mutation"
                    let stderrLines = stderr |> Seq.filter (fun line -> line.Length > 0) |> Seq.toList
                    require stderrLines.IsEmpty (sprintf "ghcp stderr was not empty: %A" stderrLines)
                    "accounts GET 200 schemaVersion 1 with two accounts/base headers/x-request-id; default switch to b serves base=b, a=a, b=b; DELETE a returns routing, removes credential and 421s a.localhost; bootstrap 409 already enabled; cross-origin and non-JSON mutations 403 with base headers; no token/device/prompt leak")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let private checkDeviceAuthSession root ghcpExecutable mockExecutable =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0016b-auth-")

        try
            let home = Path.Combine(scratch.FullName, "home")
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture [ "--device-script"; "token" ]

            try
                let mockUrl = localUrl mockPort
                let env =
                    [ "GHCP_HOME", Some home
                      "GHCP_GITHUB_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_API_BASE_URL", Some mockUrl
                      "GHCP_GITHUB_TOKEN", None
                      "GHCP_USE_ENV_PROXY", None
                      "NO_COLOR", Some "1"
                      yield! editorOffEnv
                      yield! clearedProxyEnv ]
                authAccounts root ghcpExecutable env home [ "a" ]
                writeConfig home """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a"}}}""" false
                let args = [ "--github-api-base-url"; mockUrl; "--github-base-url"; mockUrl ]

                withObservedGhcp root ghcpExecutable env args false (fun port child stdout stderr ->
                    waitReady port child stdout stderr
                    use client = createClient ()
                    client.Timeout <- timeout
                    let url = localUrl port
                    let baseHeaders = [ ("Host", "localhost") ]
                    let forbidden =
                        [ "ghu_FAKE_device_flow_0001"; "mock-device-code-0001"; "mock-copilot-token-0001"
                          "You are a concise assistant" ]
                    let started =
                        send client url HttpMethod.Post "/dashboard/api/accounts"
                            (Some """{"accountName":"work","hostname":"work-account.localhost"}""")
                            (Some "application/json") baseHeaders
                    requireStatus started 202 "add work"
                    requireBaseHeaders started "add work"
                    let startedText = bodyText started
                    use startedDoc = JsonDocument.Parse startedText
                    let startedRoot = startedDoc.RootElement
                    forbidJson startedRoot forbidden "add work"
                    let authentication = startedRoot.GetProperty("authentication")
                    let id = authentication.GetProperty("id").GetString()
                    require (not (String.IsNullOrEmpty id)) "authentication id empty"
                    require (authentication.GetProperty("state").GetString() = "pending") "authentication state not pending"
                    let authorization = authentication.GetProperty("authorization")
                    require (not (String.IsNullOrEmpty(authorization.GetProperty("userCode").GetString())))
                        "authorization userCode empty"
                    require (not (String.IsNullOrEmpty(authorization.GetProperty("verificationUri").GetString())))
                        "authorization verificationUri empty"
                    require (not (String.IsNullOrEmpty(authorization.GetProperty("expiresAt").GetString())))
                        "authorization expiresAt empty"
                    let clock = Stopwatch.StartNew()
                    let mutable state = "pending"
                    let mutable successful = false
                    while state = "pending" && clock.Elapsed < TimeSpan.FromSeconds 20.0 do
                        let polled =
                            send client url HttpMethod.Get ("/dashboard/api/account-auth/" + Uri.EscapeDataString id)
                                None None baseHeaders
                        requireStatus polled 200 "poll auth"
                        requireBaseHeaders polled "poll auth"
                        let text = bodyText polled
                        use document = JsonDocument.Parse text
                        forbidJson document.RootElement forbidden "poll auth"
                        state <- document.RootElement.GetProperty("authentication").GetProperty("state").GetString()
                        if state = "succeeded" then successful <- true
                        elif state = "pending" then
                            System.Threading.Tasks.Task.Delay(20).GetAwaiter().GetResult()

                    require successful (sprintf "authentication did not succeed in 20s (state %A)" state)
                    let accounts = send client url HttpMethod.Get "/dashboard/api/accounts" None None baseHeaders
                    requireStatus accounts 200 "accounts after work"
                    use accountsDoc = JsonDocument.Parse(bodyText accounts)
                    let rows = accountsDoc.RootElement.GetProperty("accounts")
                    let mutable names = []
                    for row in rows.EnumerateArray() do
                        names <- names @ [ row.GetProperty("name").GetString() ]
                    require (List.sort names = [ "a"; "work" ]) (sprintf "accounts after work %A" names)
                    let workModels =
                        send client url HttpMethod.Get "/dashboard/api/models" None None [ ("Host", "work-account.localhost") ]
                    requireStatus workModels 200 "work host"
                    use workDoc = JsonDocument.Parse(bodyText workModels)
                    require (workDoc.RootElement.GetProperty("target").GetProperty("name").GetString() = "work")
                        "work host models target"
                    let removed = send client url HttpMethod.Delete "/dashboard/api/accounts/work" None None baseHeaders
                    requireStatus removed 200 "delete work"
                    let gone =
                        send client url HttpMethod.Get "/dashboard/api/models" None None [ ("Host", "work-account.localhost") ]
                    requireStatus gone 421 "deleted work host"
                    let unknown =
                        send client url HttpMethod.Get "/dashboard/api/account-auth/unknown-id" None None baseHeaders
                    requireStatus unknown 404 "unknown session"
                    require (bodyText unknown = """{"error":{"message":"Account authentication session was not found.","type":"invalid_request_error"}}""")
                        (sprintf "unknown session body %s" (truncate unknown.Body))
                    let stderrLines = stderr |> Seq.filter (fun line -> line.Length > 0) |> Seq.toList
                    require stderrLines.IsEmpty (sprintf "ghcp stderr was not empty: %A" stderrLines)
                    "POST accounts 202 pending with user code/URI; poll succeeds; work listed and work-account.localhost serves it; DELETE work 421s the host; unknown session 404 exact; no token/device-code leak")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        recordCase results "Goal 0016b account API mutations" (fun () ->
            checkAccountApiMutations root ghcpExecutable mockExecutable)
        recordCase results "Goal 0016b dashboard device-auth session" (fun () ->
            checkDeviceAuthSession root ghcpExecutable mockExecutable)
        ()
