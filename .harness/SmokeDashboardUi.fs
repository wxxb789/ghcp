namespace Ghcp.Harness

module SmokeDashboardUi =

    open System.IO
    open System.Net
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Security.Cryptography
    open System.Text
    open SmokeSupport

    let private shell = "/dashboard"
    let private unknown = "/dashboard/assets/nope.js"

    let private assets =
        [ "/dashboard/assets/app.js", "assets/app.js", "text/javascript; charset=utf-8"
          "/dashboard/assets/app.css", "assets/app.css", "text/css; charset=utf-8"
          "/dashboard/theme-init.js", "theme-init.js", "text/javascript; charset=utf-8" ]

    let private csp =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'; object-src 'none'"

    let private restricted =
        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}"""

    let private get (client: HttpClient) (url: string) (path: string) (host: string) (headers: (string * string) list) =
        use request = new HttpRequestMessage(HttpMethod.Get, url + path)
        request.Headers.Host <- host
        for name, value in headers do
            request.Headers.Add(name, value)
        client.Send(request, HttpCompletionOption.ResponseContentRead)

    let private body (response: HttpResponseMessage) =
        response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()

    let private status (response: HttpResponseMessage) label expected =
        let actual = int response.StatusCode
        if actual <> expected then
            failwithf "%s: expected HTTP %d, got %d: %s" label expected actual (truncate (body response))

    let private header (response: HttpResponseMessage) label name expected =
        let values (headers: HttpHeaders) =
            match headers.TryGetValues name with
            | true, values -> Some(List.ofSeq values)
            | _ -> None
        let actual =
            match values response.Headers with
            | Some _ as value -> value
            | None -> values response.Content.Headers
        require (actual = expected) (sprintf "%s: %s was %A, expected %A" label name actual expected)

    let private baseHeaders response label =
        for name, value in
            [ "cache-control", "no-store"
              "cross-origin-resource-policy", "same-origin"
              "referrer-policy", "no-referrer"
              "x-content-type-options", "nosniff"
              "x-frame-options", "DENY" ] do
            header response label name (Some [ value ])

    let private artifactBody root (response: HttpResponseMessage) label relativePath =
        let expected = File.ReadAllBytes(Path.Combine(root, "artifacts", "ui", relativePath))
        let actual = body response
        require (bytesEqual actual expected)
            (sprintf "%s: body differs from artifacts/ui/%s (%d instead of %d bytes or byte mismatch)"
                label relativePath actual.Length expected.Length)
        require (bytesEqual (SHA256.HashData actual) (SHA256.HashData expected))
            (sprintf "%s: SHA-256 differs from artifacts/ui/%s" label relativePath)

    let private withDashboard root ghcpExecutable mockExecutable action =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0017a-")
        try
            let capture = Path.Combine(scratch.FullName, "capture")
            Directory.CreateDirectory capture |> ignore
            let mockPort, mock = startMock root mockExecutable capture []
            withChild mock (fun _ ->
                let env =
                    [ "GHCP_HOME", Some(Path.Combine(scratch.FullName, "home"))
                      "GHCP_GITHUB_TOKEN", None
                      "GHCP_USE_ENV_PROXY", None
                      "NO_COLOR", Some "1"
                      yield! clearedProxyEnv ]
                // withObservedGhcp applies editorOffEnv.
                withObservedGhcp root ghcpExecutable env (mockStartArgs mockPort) false (fun port child _ _ ->
                    require (Proc.waitForTcpUntilStopped "127.0.0.1" port timeout (fun () -> child.Process.HasExited))
                        (sprintf "ghcp did not listen on %d (log %s)" port child.LogPath)
                    action (localUrl port)))
        finally
            Directory.Delete(scratch.FullName, recursive = true)

    let private checkSeries total summary action =
        let mutable passed = 0
        let check step =
            step ()
            passed <- passed + 1
        try
            action check
            sprintf "%d/%d requests passed: %s" passed total summary
        with ex ->
            let first = Output.failLines ex.Message |> List.tryHead |> Option.defaultValue ex.Message
            failwithf "%d/%d requests passed; first failure: %s" passed total first

    let private checkAssets root ghcpExecutable mockExecutable =
        let variants =
            [ [ ("Accept-Encoding", "br, gzip") ], Some [ "br" ], ".br"
              [ ("Accept-Encoding", "gzip") ], Some [ "gzip" ], ".gz"
              [], None, "" ]
        checkSeries (2 + assets.Length * variants.Length) "shell CSP, raw/Brotli/gzip bytes and SHA-256, asset headers, unknown route 404" (fun check ->
            withDashboard root ghcpExecutable mockExecutable (fun url ->
                // Verify the wire bytes; the ordinary smoke client transparently decodes assets.
                let handler = new SocketsHttpHandler(UseProxy = false, AutomaticDecompression = DecompressionMethods.None)
                use client = new HttpClient(handler, disposeHandler = true)
                client.Timeout <- timeout
                check (fun () ->
                    use response = get client url shell "localhost" [ ("Accept-Encoding", "br, gzip") ]
                    status response shell 200
                    header response shell "content-type" (Some [ "text/html; charset=utf-8" ])
                    header response shell "content-security-policy" (Some [ csp ])
                    header response shell "vary" (Some [ "Accept-Encoding" ])
                    header response shell "content-encoding" None
                    baseHeaders response shell
                    artifactBody root response shell "index.html")
                for path, relativePath, contentType in assets do
                    for accept, encoding, suffix in variants do
                        check (fun () ->
                            let label = sprintf "%s (%s)" path (encoding |> Option.map List.head |> Option.defaultValue "identity")
                            use response = get client url path "localhost" accept
                            status response label 200
                            header response label "content-type" (Some [ contentType ])
                            header response label "content-encoding" encoding
                            header response label "vary" (Some [ "Accept-Encoding" ])
                            baseHeaders response label
                            for name in [ "content-security-policy"; "etag"; "last-modified" ] do
                                header response label name None
                            artifactBody root response label (relativePath + suffix))
                check (fun () ->
                    use response = get client url unknown "localhost" []
                    status response unknown 404
                    header response unknown "x-frame-options" None)))

    let private checkAccess root ghcpExecutable mockExecutable =
        let paths = shell :: (assets |> List.map (fun (path, _, _) -> path))
        let denied =
            [ "foreign Origin", "localhost", [ ("Origin", "http://evil.example") ]
              "cross-site fetch", "localhost", [ ("Sec-Fetch-Site", "cross-site") ]
              "foreign Host", "example.com", [] ]
        checkSeries (1 + paths.Length * (1 + denied.Length)) "loopback 200, three local-access denials per route, unknown route 404" (fun check ->
            withDashboard root ghcpExecutable mockExecutable (fun url ->
                use client = createClient ()
                client.Timeout <- timeout
                for path in paths do
                    check (fun () ->
                        use response = get client url path "localhost" []
                        status response path 200
                        baseHeaders response path)
                    for reason, host, headers in denied do
                        check (fun () ->
                            let label = sprintf "%s (%s)" path reason
                            use response = get client url path host headers
                            status response label 403
                            baseHeaders response label
                            header response label "content-security-policy" None
                            let contentType = response.Content.Headers.ContentType
                            require (not (isNull contentType) && contentType.MediaType = "application/json")
                                (sprintf "%s: expected JSON error content type, got %A" label contentType)
                            let actual = body response
                            require (Encoding.UTF8.GetString actual = restricted)
                                (sprintf "%s: unexpected JSON denial: %s" label (truncate actual)))
                check (fun () ->
                    use response = get client url unknown "localhost" []
                    status response unknown 404)))

    let run root ghcpExecutable mockExecutable (results: ResizeArray<SmokeCase>) : unit =
        recordCase results "Goal 0017a dashboard UI shell and assets" (fun () ->
            checkAssets root ghcpExecutable mockExecutable)
        recordCase results "Goal 0017a dashboard access guard on shell and assets" (fun () ->
            checkAccess root ghcpExecutable mockExecutable)
