namespace Ghcp.Harness

module Smoke =

    open System
    open System.IO
    open System.Net
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Text
    open System.Text.Json

    type SmokeCase =
        { Name: string
          Passed: bool
          Detail: string }

    type private HttpResult =
        { Status: int
          Body: byte[]
          MediaType: string }

    let private mockErrorBody : byte[] =
        Encoding.UTF8.GetBytes("""{"error":{"message":"mock upstream error","type":"upstream_error"}}""")

    let private streamDone : byte[] = Encoding.UTF8.GetBytes("data: [DONE]\n\n")

    let private createClient () : HttpClient =
        let handler = new SocketsHttpHandler()
        handler.UseProxy <- false
        handler.AutomaticDecompression <- DecompressionMethods.All
        let client = new HttpClient(handler, disposeHandler = true)
        client.Timeout <- TimeSpan.FromMinutes 5.0
        client

    let private post (client: HttpClient) (url: string) (body: byte[]) : HttpResult =
        use content = new ByteArrayContent(body)
        content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
        use request = new HttpRequestMessage(HttpMethod.Post, url)
        request.Content <- content
        use response = client.Send(request, HttpCompletionOption.ResponseContentRead)
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()

        { Status = int response.StatusCode
          Body = bytes
          MediaType =
            match response.Content.Headers.ContentType with
            | null -> ""
            | contentType -> defaultArg (Option.ofObj contentType.MediaType) "" }

    let private postControl (client: HttpClient) (url: string) (json: string) : unit =
        let result = post client url (Encoding.UTF8.GetBytes json)

        if result.Status <> 204 then
            failwithf "mock control endpoint returned %d" result.Status

    let private truncate (bytes: byte[]) : string =
        let text = Encoding.UTF8.GetString(bytes)

        if text.Length <= 160 then
            text
        else
            text.Substring(0, 160) + "..."

    let private bytesEqual (left: byte[]) (right: byte[]) : bool = left.AsSpan().SequenceEqual right

    let private scenePath (root: string) (scenario: string) (fileName: string) : string =
        Path.Combine(root, "bench", "scenarios", scenario, fileName)

    let private startMock
        (root: string)
        (executable: string)
        (captureDirectory: string)
        (extraArguments: string list)
        : int * Proc.ChildProcess =
        let port = Proc.findFreePort ()
        let arguments = [ "--port"; string port; "--scenarios"; Path.Combine(root, "bench", "scenarios") ] @ extraArguments
        port, Proc.startReady root "mock" [ ("GHCP_MOCK_CAPTURE_DIR", captureDirectory) ] executable arguments port

    let private startGhcp (root: string) (executable: string) (mockPort: int) : int * Proc.ChildProcess =
        let port = Proc.findFreePort ()

        let arguments =
            [ "start"
              "--port"
              string port
              "--github-token"
              "mock-github-token"
              "--github-api-base-url"
              sprintf "http://127.0.0.1:%d" mockPort ]

        port, Proc.startReady root "ghcp" [] executable arguments port

    let private runChatCases (root: string) (client: HttpClient) (ghcpPort: int) (results: ResizeArray<SmokeCase>) : unit =
        for path in [ "/chat/completions"; "/v1/chat/completions" ] do
            let s1Request = File.ReadAllBytes(scenePath root "s1" "request.json")
            let s1Expected = File.ReadAllBytes(scenePath root "s1" "response.json")

            let s1 = post client (sprintf "http://127.0.0.1:%d%s" ghcpPort path) s1Request

            results.Add
                { Name = "chat-non-stream " + path
                  Passed = s1.Status = 200 && bytesEqual s1.Body s1Expected && s1.MediaType = "application/json"
                  Detail = sprintf "status %d, %d bytes" s1.Status s1.Body.Length }

            let s2Request = File.ReadAllBytes(scenePath root "s2" "request.json")
            let s2Expected = File.ReadAllBytes(scenePath root "s2" "response.sse")

            let s2 = post client (sprintf "http://127.0.0.1:%d%s" ghcpPort path) s2Request
            let endsWithDone = s2.Body.Length >= streamDone.Length && bytesEqual (s2.Body.[s2.Body.Length - streamDone.Length ..]) streamDone

            results.Add
                { Name = "chat-stream " + path
                  Passed = s2.Status = 200 && bytesEqual s2.Body s2Expected && s2.MediaType = "text/event-stream" && endsWithDone
                  Detail = sprintf "status %d, %d bytes, [DONE] %b" s2.Status s2.Body.Length endsWithDone }

    let run (root: string) (rid: string) (reusePublished: bool) : SmokeCase list =
        let projects = [ "src/Ghcp/Ghcp.csproj"; "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj" ]

        let artifacts =
            if reusePublished then
                Publish.reusableArtifacts root rid projects
            else
                Publish.publishProjects root rid projects
        let ghcp = artifacts |> List.find (fun artifact -> artifact.Project = "src/Ghcp/Ghcp.csproj")
        let mock = artifacts |> List.find (fun artifact -> artifact.Project = "tools/Ghcp.MockUpstream/Ghcp.MockUpstream.csproj")
        let results = ResizeArray<SmokeCase>()
        let clients = new System.Collections.Generic.List<Proc.ChildProcess>()
        let captureDirectory = Path.Combine(root, "artifacts", "mock-captures")

        if Directory.Exists captureDirectory then
            Directory.Delete(captureDirectory, recursive = true)

        Directory.CreateDirectory captureDirectory |> ignore

        try
            let stageClient = createClient ()

            try
                let mockPort, mockChild = startMock root mock.Executable captureDirectory []
                clients.Add mockChild
                let ghcpPort, ghcpChild = startGhcp root ghcp.Executable mockPort
                clients.Add ghcpChild

                runChatCases root stageClient ghcpPort results

                let controlUrl = sprintf "http://127.0.0.1:%d/__mock/control" mockPort
                let s1Request = File.ReadAllBytes(scenePath root "s1" "request.json")

                for status in [ 500; 429 ] do
                    postControl stageClient controlUrl (sprintf """{"errorStatus":%d}""" status)
                    let response = post stageClient (sprintf "http://127.0.0.1:%d/chat/completions" ghcpPort) s1Request

                    results.Add
                        { Name = sprintf "upstream-%d passthrough" status
                          Passed = response.Status = status && bytesEqual response.Body mockErrorBody
                          Detail = sprintf "status %d, body %s" response.Status (truncate response.Body) }

                postControl stageClient controlUrl """{"errorStatus":null}"""
            finally
                stageClient.Dispose()

            let closedPort = Proc.findFreePort ()
            let refusedMockPort, refusedMock =
                startMock root mock.Executable captureDirectory [ "--api-base"; sprintf "http://127.0.0.1:%d" closedPort ]
            clients.Add refusedMock
            let refusedGhcpPort, refusedGhcp = startGhcp root ghcp.Executable refusedMockPort
            clients.Add refusedGhcp

            let refusedClient = createClient ()

            try
                let response =
                    post refusedClient (sprintf "http://127.0.0.1:%d/chat/completions" refusedGhcpPort) (File.ReadAllBytes(scenePath root "s1" "request.json"))

                let errorType =
                    try
                        use document = JsonDocument.Parse(response.Body)
                        document.RootElement.GetProperty("error").GetProperty("type").GetString()
                    with _ ->
                        ""

                results.Add
                    { Name = "refused-upstream 500 error"
                      Passed = response.Status = 500 && errorType = "error"
                      Detail =
                        sprintf
                            "status %d, type %s"
                            response.Status
                            (defaultArg (Option.ofObj errorType) "") }
            finally
                refusedClient.Dispose()

            let rejectingMockPort, rejectingMock =
                startMock root mock.Executable captureDirectory [ "--token-status"; "401" ]
            clients.Add rejectingMock
            let secret = "ghp_smoke_secret_0001"

            let rejected =
                Proc.runCapture
                    root
                    []
                    (Some(TimeSpan.FromSeconds 30.0))
                    ghcp.Executable
                    [ "start"
                      "--port"
                      string (Proc.findFreePort ())
                      "--github-token"
                      secret
                      "--github-api-base-url"
                      sprintf "http://127.0.0.1:%d" rejectingMockPort ]

            let output = Output.combined rejected.Stdout rejected.Stderr

            results.Add
                { Name = "rejected-token-exchange exit"
                  Passed = rejected.ExitCode <> 0 && not (output.Contains(secret, StringComparison.Ordinal))
                  Detail = sprintf "exit %d, token leaked %b, output %s" rejected.ExitCode (output.Contains(secret, StringComparison.Ordinal)) (truncate (Encoding.UTF8.GetBytes output)) }

            let exposed =
                Proc.runCapture
                    root
                    []
                    (Some(TimeSpan.FromSeconds 30.0))
                    ghcp.Executable
                    [ "start"
                      "--port"
                      string (Proc.findFreePort ())
                      "--host"
                      "0.0.0.0"
                      "--github-token"
                      secret
                      "--github-api-base-url"
                      sprintf "http://127.0.0.1:%d" rejectingMockPort ]

            let warningOnStderr =
                exposed.Stderr.Contains("warning", StringComparison.Ordinal)
                && exposed.Stderr.Contains("0.0.0.0", StringComparison.Ordinal)

            results.Add
                { Name = "non-loopback bind warning"
                  Passed = exposed.ExitCode <> 0 && warningOnStderr
                  Detail = sprintf "exit %d, stderr %s" exposed.ExitCode (truncate (Encoding.UTF8.GetBytes exposed.Stderr)) }

            List.ofSeq results
        finally
            for child in clients do
                Proc.stopChild child
