namespace Ghcp.Harness

module SmokeDashboardRefresh =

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

        match body, contentType with
        | Some text, mediaType ->
            let content = new ByteArrayContent(Encoding.UTF8.GetBytes text)
            match mediaType with
            | Some value -> content.Headers.ContentType <- MediaTypeHeaderValue.Parse(value)
            | None -> ()
            request.Content <- content
        | None, Some mediaType ->
            let content = new ByteArrayContent([||])
            content.Headers.ContentType <- MediaTypeHeaderValue.Parse(mediaType)
            request.Content <- content
        | None, None -> ()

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

    let private checkMetadataRefresh root ghcpExecutable mockExecutable =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0016c-refresh-")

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
                    let refresh =
                        send client url HttpMethod.Post "/dashboard/api/refresh" None None baseHeaders
                    requireStatus refresh 200 "refresh"
                    requireBaseHeaders refresh "refresh"
                    let rid = header refresh "x-request-id"
                    let parsedRid, _ = Guid.TryParse rid
                    require parsedRid (sprintf "refresh x-request-id is not a UUID: %A" rid)
                    let text = bodyText refresh
                    require (not (text.Contains("/dashboard/api/refresh", StringComparison.Ordinal))) "refresh body echoed its path"
                    use document = JsonDocument.Parse text
                    let rootElement = document.RootElement
                    forbidJson rootElement forbidden "refresh"
                    require (rootElement.GetProperty("schemaVersion").GetInt32() = 1) "refresh schemaVersion"
                    let aggregate = rootElement.GetProperty("status").GetString()
                    require (List.contains aggregate [ "ok"; "partial"; "unavailable" ])
                        (sprintf "refresh aggregate status %A" aggregate)
                    let rows = rootElement.GetProperty("accounts")
                    require (rows.GetArrayLength() = 2) "refresh accounts length"
                    let names = [ for row in rows.EnumerateArray() -> row.GetProperty("name").GetString() ]
                    require (names = [ "a"; "b" ]) (sprintf "refresh account names %A" names)
                    for row in rows.EnumerateArray() do
                        let github = row.GetProperty("github").GetProperty("status").GetString()
                        let models = row.GetProperty("models").GetProperty("status").GetString()
                        let quota = row.GetProperty("quota").GetProperty("status").GetString()
                        require (List.contains github [ "ok"; "stale"; "unavailable"; "not_applicable" ])
                            (sprintf "github status %A" github)
                        require (List.contains models [ "ok"; "stale"; "unavailable"; "not_applicable" ])
                            (sprintf "models status %A" models)
                        require (List.contains quota [ "ok"; "stale"; "unavailable"; "not_applicable" ])
                            (sprintf "quota status %A" quota)
                    let crossOrigin =
                        send client url HttpMethod.Post "/dashboard/api/refresh" None None
                            (baseHeaders @ [ ("Origin", "http://evil.example") ])
                    requireStatus crossOrigin 403 "cross-origin refresh"
                    requireBaseHeaders crossOrigin "cross-origin refresh"
                    let nonJson =
                        send client url HttpMethod.Post "/dashboard/api/refresh" None (Some "text/plain") baseHeaders
                    requireStatus nonJson 403 "non-JSON refresh"
                    requireBaseHeaders nonJson "non-JSON refresh"
                    let requests =
                        send client url HttpMethod.Get "/dashboard/api/requests" None None baseHeaders
                    requireStatus requests 200 "requests"
                    requireBaseHeaders requests "requests"
                    let requestsText = bodyText requests
                    require (not (requestsText.Contains("dashboard/api/refresh", StringComparison.Ordinal)))
                        "requests listed dashboard refresh calls"
                    use requestsDoc = JsonDocument.Parse requestsText
                    for listName in [ "active"; "recent" ] do
                        let mutable listElement = Unchecked.defaultof<JsonElement>
                        if requestsDoc.RootElement.TryGetProperty(listName, &listElement) then
                            for item in listElement.EnumerateArray() do
                                let mutable endpointElement = Unchecked.defaultof<JsonElement>
                                if item.TryGetProperty("endpoint", &endpointElement) then
                                    require (endpointElement.GetString() <> "/dashboard/api/refresh")
                                        "requests recorded a refresh call"
                    "POST refresh 200 schemaVersion 1, aggregate/account statuses, base headers/x-request-id and no token/prompt leak; cross-origin and text/plain 403; requests excludes refresh calls")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        recordCase results "Goal 0016c dashboard metadata refresh" (fun () ->
            checkMetadataRefresh root ghcpExecutable mockExecutable)
        ()
