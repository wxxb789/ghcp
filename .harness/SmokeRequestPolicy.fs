namespace Ghcp.Harness

module SmokeRequestPolicy =

    open System
    open System.IO
    open System.Net.Http
    open System.Text
    open System.Text.Json
    open SmokeSupport

    let private capturedBodies (captureDirectory: string) (path: string) : string array =
        capturedRequests captureDirectory
        |> Array.filter (fun request -> request.GetProperty("path").GetString() = path)
        |> Array.choose (fun request ->
            let body = request.GetProperty("body").GetString()
            if isNull body then None else Some body)

    let private startScenario root ghcpExecutable mockExecutable config =
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-0011b-")
        let home = Path.Combine(scratch.FullName, "home")
        let capture = Path.Combine(scratch.FullName, "capture")
        writeConfig home config false
        let mockPort, mock = startMock root mockExecutable capture []
        let client = createClient ()
        client.Timeout <- timeout
        let env =
            [ "GHCP_HOME", Some home
              "MODEL_FALLBACK_CLAUDE_OPUS", None
              "MODEL_FALLBACK_CLAUDE_SONNET", None
              "MODEL_FALLBACK_CLAUDE_HAIKU", None
              yield! clearedProxyEnv ]
        let port, proxy =
            startGhcpWithEnv root ghcpExecutable env (mockStartArgs mockPort)
        scratch, capture, client, mock, proxy, port

    let private withScenario root ghcpExecutable mockExecutable config action =
        let scratch, capture, client, mock, proxy, port =
            startScenario root ghcpExecutable mockExecutable config
        try
            withChild mock (fun _ ->
                withChild proxy (fun _ ->
                    try action client capture port
                    finally client.Dispose ()))
        finally
            scratch.Delete(recursive = true)

    let run (root: string) (ghcpExecutable: string) (mockExecutable: string) (results: ResizeArray<SmokeCase>) : unit =
        recordCase results "responses-auto-compact-input" (fun () ->
            withScenario root ghcpExecutable mockExecutable """{"responsesApiAutoCompactInput":true}""" (fun client capture port ->
                let request =
                    """{"model":"gpt-4.1","store":false,"input":[{"type":"message","role":"user","content":"pre"},{"type":"compaction","id":"c1","encrypted_content":"cipher"},{"type":"message","role":"user","content":"post"}]}"""
                let response = post client (localUrl port + "/v1/responses") (Encoding.UTF8.GetBytes request)
                require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
                let bodies = capturedBodies capture "/responses"
                require (bodies.Length = 1) (sprintf "expected one /responses capture, saw %d" bodies.Length)
                use document = JsonDocument.Parse bodies.[0]
                let input = document.RootElement.GetProperty("input")
                require (input.GetArrayLength() = 2) (sprintf "expected 2 input items, saw %d" (input.GetArrayLength()))
                require (input.[0].GetProperty("type").GetString() = "compaction") "first item is not compaction"
                require (input.[1].GetProperty("content").GetString() = "post") "second item is not post"
                require (not (bodies.[0].Contains("\"pre\"", StringComparison.Ordinal))) "pre message survived"
                "200; input has 2 items (compaction, post); pre absent"))

        recordCase results "responses-context-management-config" (fun () ->
            withScenario
                root
                ghcpExecutable
                mockExecutable
                """{"responsesApiAutoContextManagement":true,"responsesApiContextManagementModels":["gpt-4.1"]}"""
                (fun client capture port ->
                    let request = """{"model":"gpt-4.1","store":false,"input":"hi"}"""
                    let response = post client (localUrl port + "/v1/responses") (Encoding.UTF8.GetBytes request)
                    require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
                    let bodies = capturedBodies capture "/responses"
                    require (bodies.Length = 1) (sprintf "expected one /responses capture, saw %d" bodies.Length)
                    use document = JsonDocument.Parse bodies.[0]
                    let context = document.RootElement.GetProperty("context_management")
                    require (context.GetArrayLength() = 1) (sprintf "context_management length %d" (context.GetArrayLength()))
                    require (context.[0].GetProperty("type").GetString() = "compaction") "type is not compaction"
                    require (context.[0].GetProperty("compact_threshold").GetInt64() = 50000L) "threshold is not 50000"
                    "200; context_management compaction threshold 50000"))

        recordCase results "accept-tool-reference-count" (fun () ->
            withScenario root ghcpExecutable mockExecutable """{"acceptToolReference":true}""" (fun client _ port ->
                let request =
                    """{"model":"claude-sonnet-4.5","max_tokens":16,"tools":[{"name":"lookup","input_schema":{"type":"object"}}],"messages":[{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":[{"type":"tool_reference","tool_name":"lookup"}]}]}]}"""
                let response = post client (localUrl port + "/v1/messages/count_tokens") (Encoding.UTF8.GetBytes request)
                require (response.Status = 200) (sprintf "status %d, body %s" response.Status (truncate response.Body))
                use document = JsonDocument.Parse response.Body
                let tokens = document.RootElement.GetProperty("input_tokens")
                require (tokens.ValueKind = JsonValueKind.Number) "input_tokens is not numeric"
                sprintf "200; input_tokens=%d" (tokens.GetInt64())))
