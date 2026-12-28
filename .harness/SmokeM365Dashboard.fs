namespace Ghcp.Harness

module SmokeM365Dashboard =

    open System
    open System.Collections.Concurrent
    open System.Collections.Generic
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
        (headers: (string * string) list)
        : Reply =
        use request = new HttpRequestMessage(method, url + path)

        for name, value in headers do
            if String.Equals(name, "Host", StringComparison.OrdinalIgnoreCase) then
                request.Headers.Host <- value
            else
                request.Headers.TryAddWithoutValidation(name, value) |> ignore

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

    let private checkUnregistered root ghcpExecutable mockExecutable =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0019c-m365-")

        try
            let home = Path.Combine(scratch.FullName, "home")
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture []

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
                let args =
                    [ "--github-token"; "mock-github-token"
                      "--github-api-base-url"; mockUrl
                      "--github-base-url"; mockUrl ]

                withObservedGhcp root ghcpExecutable env args false (fun port child stdout stderr ->
                    waitReady port child stdout stderr
                    use client = createClient ()
                    client.Timeout <- timeout
                    let url = localUrl port
                    let before = countCapturedPaths capture "/copilot_internal/v2/token"
                    let reply =
                        send client url HttpMethod.Get "/dashboard/api/m365" [ ("Host", "localhost") ]
                    require (reply.Status = 200)
                        (sprintf "GET /dashboard/api/m365: expected 200, got %d: %s" reply.Status (truncate reply.Body))
                    require (reply.MediaType = "application/json")
                        (sprintf "GET /dashboard/api/m365 content type %A" reply.MediaType)
                    for name, value in
                        [ "cache-control", "no-store"
                          "cross-origin-resource-policy", "same-origin"
                          "referrer-policy", "no-referrer"
                          "x-content-type-options", "nosniff"
                          "x-frame-options", "DENY" ] do
                        require (header reply name = value)
                            (sprintf "GET /dashboard/api/m365: %s was %A, expected %A" name (header reply name) value)
                    let parsedRid, _ = Guid.TryParse(header reply "x-request-id")
                    require parsedRid (sprintf "x-request-id is not a UUID: %A" (header reply "x-request-id"))
                    use document = JsonDocument.Parse(Encoding.UTF8.GetString reply.Body)
                    let state = document.RootElement
                    require (state.GetProperty("registered").GetBoolean() = false) "registered was not false"
                    require (state.GetProperty("endpoint").GetString() = "https://loki.delve.office.com/api/v1/llmapi")
                        "endpoint is not the default M365 gateway"
                    let endpoints =
                        [ for item in state.GetProperty("endpoints").EnumerateArray() -> item.GetString() ]
                    require
                        (endpoints =
                            [ "https://loki.delve.office.com/api/v1/llmapi"
                              "https://df.loki.delve.office.com/api/v1/llmapi"
                              "https://msit.loki.delve.office.com/api/v1/llmapi" ])
                        (sprintf "endpoints %A" endpoints)
                    require (state.GetProperty("modelCount").GetInt32() = 0) "modelCount was not 0"
                    require (state.GetProperty("models").GetArrayLength() = 0) "models was not empty"
                    let after = countCapturedPaths capture "/copilot_internal/v2/token"
                    require (before = after) (sprintf "dashboard read acquired a token (%d -> %d)" before after)
                    require (not (File.Exists(Path.Combine(home, "credentials.json"))))
                        "dashboard read wrote credentials"
                    "GET /dashboard/api/m365 200 registered:false default endpoint/built-ins modelCount:0; base headers/x-request-id; no token acquisition")
            finally
                Proc.stopChild mock
        finally
            try
                Directory.Delete(scratch.FullName, recursive = true)
            with _ ->
                ()

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        recordCase results "Goal 0019c m365 dashboard unregistered" (fun () ->
            checkUnregistered root ghcpExecutable mockExecutable)
        ()
