namespace Ghcp.Harness

module SmokeCliOps =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open System.Text.Json.Nodes
    open SmokeSupport

    let private runCli root executable env arguments =
        Proc.runCapture root (editorOffEnv @ env) (Some timeout) (Proc.publishedExecutable root executable) arguments

    let private parseObject (text: string) =
        JsonNode.Parse(text) |> Option.ofObj

    let private jsonString (node: JsonNode) (name: string) =
        match node.[name] with
        | :? JsonValue as value -> value.GetValue<string>()
        | _ -> failwithf "%s is not a string" name

    let private jsonBool (node: JsonNode) (name: string) =
        match node.[name] with
        | :? JsonValue as value -> value.GetValue<bool>()
        | _ -> failwithf "%s is not a boolean" name

    let rec private hasProperty (name: string) (node: JsonElement) =
        match node.ValueKind with
        | JsonValueKind.Object ->
            node.EnumerateObject()
            |> Seq.exists (fun property -> property.Name = name || hasProperty name property.Value)
        | JsonValueKind.Array ->
            node.EnumerateArray() |> Seq.exists (hasProperty name)
        | _ -> false

    let private debugAndSelfcheck (root: string) (executable: string) (home: string) : string =
        let env = [ "GHCP_HOME", Some home; "GHCP_EDITOR_VERSION_URL", Some "off" ]
        Directory.CreateDirectory home |> ignore
        let debug = runCli root executable env [ "debug"; "--json" ]
        require (debug.ExitCode = 0) (sprintf "debug --json exited %d: %s" debug.ExitCode (truncate (Encoding.UTF8.GetBytes debug.Stderr)))
        let document =
            match parseObject debug.Stdout with
            | Some value -> value
            | None -> failwith "debug --json did not print a JSON object"
        let runtime = document.["runtime"]
        let paths = document.["paths"]
        let m365 = document.["m365"]
        require (jsonString document "version" <> "") "debug version is empty"
        require (jsonString runtime "name" = "ghcp") "debug runtime.name is not ghcp"
        require (jsonString runtime "rid" <> "") "debug runtime.rid is empty"
        require (jsonString paths "APP_DIR" = home) "debug APP_DIR is not the temp home"
        require (not (jsonBool document "configExists")) "debug configExists ignored the absent config"
        require (not (jsonBool document "tokenExists")) "debug tokenExists ignored the absent credentials"
        require (not (jsonBool document "credentialMigrationPending")) "debug migration flag is not false"
        let order =
            m365.["configuredOrder"].AsArray()
            |> Seq.map (fun item -> item.GetValue<string>())
            |> Seq.toList
        require (order = [ "winrt"; "msal" ]) (sprintf "debug configuredOrder is %A" order)
        let backends = m365.["backends"].AsArray() |> Seq.toList
        require (backends.Length = 2) "debug backends does not have two entries"
        let kinds =
            backends
            |> List.map (fun backend -> jsonString backend "name", backend.["install"].["kind"].GetValue<string>())
        require (List.map fst kinds = order) (sprintf "debug backends are %A" kinds)

        let selfcheck = runCli root executable env [ "selfcheck"; "--json" ]
        require (selfcheck.ExitCode = 0) (sprintf "selfcheck --json exited %d: %s" selfcheck.ExitCode (truncate (Encoding.UTF8.GetBytes selfcheck.Stdout)))
        let result =
            match parseObject selfcheck.Stdout with
            | Some value -> value
            | None -> failwith "selfcheck --json did not print a JSON object"
        require (jsonBool result "ok") "selfcheck did not pass on a clean build"
        require (result.["failedCount"].GetValue<int>() = 0) "selfcheck failedCount is not zero"
        let encodings =
            result.["probes"].AsArray()
            |> Seq.map (fun probe ->
                require (probe.["ok"].GetValue<bool>()) "a tokenizer probe failed"
                probe.["encoding"].GetValue<string>(), probe.["tokenCount"].GetValue<int>())
            |> Seq.toList
        require (encodings |> List.map fst = [ "o200k_base"; "cl100k_base" ]) (sprintf "selfcheck encodings are %A" encodings)
        require (encodings |> List.forall (fun (_, tokens) -> tokens > 0)) "a tokenizer probe counted zero tokens"
        let names =
            result.["runtimeProbes"].AsArray()
            |> Seq.map (fun probe ->
                require (probe.["ok"].GetValue<bool>()) (sprintf "runtime probe %s failed" (probe.["name"].GetValue<string>()))
                probe.["name"].GetValue<string>())
            |> Seq.toList
        let expected =
            [ "server-lifecycle-contract"
              "http-error-response-contract"
              "protocol-payload-contract"
              "connection-error-classification"
              "caller-cancellation"
              "dashboard-bundle-integrity"
              "m365-installed-runtime-contract" ]
        require (names = expected) (sprintf "selfcheck runtime probes are %A" names)
        sprintf "debug %s/%d backends; selfcheck 9/9 probes" (jsonString runtime "rid") backends.Length

    let private dumpFailedResponses
        (root: string)
        (ghcpExecutable: string)
        (mockExecutable: string)
        (scratch: string)
        : string =
        let capture = Path.Combine(scratch, "capture")
        let port, mock = startMock root mockExecutable capture []
        withChild mock (fun _ ->
            use client = createClient ()
            postControl client (localUrl port + "/__mock/control")
                """{"scripts":{"/responses":[{"status":400,"body":"{\"error\":{\"message\":\"smoke bad payload\",\"type\":\"invalid_request_error\"}}"}]}}"""
            let home = Path.Combine(scratch, "dump-home")
            Directory.CreateDirectory home |> ignore
            let port, child =
                startGhcpWithEnv root ghcpExecutable
                    ([ ("GHCP_HOME", Some home) ] @ clearedProxyEnv)
                    ([ "--dump-failed-payloads" ] @ mockStartArgs port)
            withChild child (fun _ ->
                let body =
                    Encoding.UTF8.GetBytes
                        """{"model":"gpt-4.1","input":"smoke dump payload","store":true}"""
                let response = post client (localUrl port + "/responses") body
                require (response.Status = 400) (sprintf "responses answered %d" response.Status)
                use responseDocument = JsonDocument.Parse response.Body
                require (responseDocument.RootElement.GetProperty("error").GetProperty("message").GetString() = "smoke bad payload")
                    "the client did not receive the upstream error"
                let dumps = Path.Combine(home, "dumps")
                require (Directory.Exists dumps) "the dumps directory was not created"
                let files = Directory.GetFiles(dumps, "400-*.json")
                require (files.Length = 1) (sprintf "dumps contains %d files instead of 1" files.Length)
                let name = Path.GetFileName files[0]
                require (Path.GetExtension name = ".json")
                    (sprintf "unexpected dump file name %s" name)
                use document = JsonDocument.Parse(File.ReadAllBytes files[0])
                let dump = document.RootElement
                require (dump.GetProperty("timestamp").GetString() |> Option.ofObj |> Option.isSome) "the dump has no timestamp"
                let error = dump.GetProperty("error")
                require (error.GetProperty("status").GetInt32() = 400) "the dump status is not 400"
                require (error.GetProperty("message").GetString() = "smoke bad payload") "the dump message is not the upstream error"
                require (not (hasProperty "headers" dump) && not (hasProperty "authorization" dump))
                    "the dump carries headers or authorization"
                let captured =
                    capturedRequests capture
                    |> Array.filter (fun request -> request.GetProperty("path").GetString() = "/responses")
                    |> Array.tryLast
                let capturedBody =
                    match captured with
                    | Some request -> request.GetProperty("body").GetString()
                    | None -> failwith "no captured /responses request"
                let dumpedPayload = JsonNode.Parse(dump.GetProperty("payload").GetRawText())
                let upstreamPayload = JsonNode.Parse(capturedBody)
                require (JsonNode.DeepEquals(dumpedPayload, upstreamPayload)) "the dump payload is not the shaped upstream body"
                let rootPayload = dumpedPayload.AsObject()
                require (rootPayload.["store"] <> null && rootPayload.["store"].GetValue<bool>() = false)
                    "the upstream body was not shaped to store=false"
                require (rootPayload.["input"].GetValue<string>() = "smoke dump payload") "the payload lost its input"
                sprintf "400 -> %s, payload store=false equals the captured upstream body" name))

    let run
        (root: string)
        (rid: string)
        (ghcpExecutable: string)
        (mockExecutable: string)
        (results: ResizeArray<SmokeCase>)
        : unit =
        ignore rid
        let scratch = Directory.CreateTempSubdirectory("ghcp-smoke-cli-ops-")
        try
            recordCase results "Goal 0021a debug and selfcheck json" (fun () ->
                debugAndSelfcheck root ghcpExecutable (Path.Combine(scratch.FullName, "cli-home")))
            recordCase results "Goal 0021a dump failed responses payload" (fun () ->
                dumpFailedResponses root ghcpExecutable mockExecutable (Path.Combine(scratch.FullName, rid)))
        finally
            if Directory.Exists scratch.FullName then
                Directory.Delete(scratch.FullName, recursive = true)
