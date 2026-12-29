namespace Ghcp.Harness

module BenchEquivalence =

    open System
    open System.IO
    open System.Net.Http
    open System.Net.Http.Headers
    open System.Text
    open System.Text.Json
    open System.Threading

    type DeltaKind =
        | Exclude
        | ChatTokenField
        | NormalizeJson
        | CompareEventLists
        | DropHeader
        | Exact
        | NormalizeErrorMessage

    let kindName =
        function
        | Exclude -> "exclude"
        | ChatTokenField -> "chat-token-field"
        | NormalizeJson -> "normalize-json"
        | CompareEventLists -> "compare-event-lists"
        | DropHeader -> "drop-header"
        | Exact -> "exact"
        | NormalizeErrorMessage -> "normalize-error-message"

    let parseKind =
        function
        | "exclude" -> Some Exclude
        | "chat-token-field" -> Some ChatTokenField
        | "normalize-json" -> Some NormalizeJson
        | "compare-event-lists" -> Some CompareEventLists
        | "drop-header" -> Some DropHeader
        | "exact" -> Some Exact
        | "normalize-error-message" -> Some NormalizeErrorMessage
        | _ -> None

    type KnownDelta =
        { Id: string
          Kind: DeltaKind
          Headers: string list
          Path: string option
          AppliesTo: string list }

    type Scenario =
        { Id: string
          ClientProtocol: string
          UpstreamWire: string
          Mode: string
          RequestPath: string
          ClientPath: string
          UpstreamPath: string }

    type ParityRow =
        { Id: string
          Bytes: string
          Reason: string }

    type TargetCapture =
        { Target: BenchProcesses.Target
          Status: int
          ClientBytes: byte[]
          UpstreamBody: string
          HeaderNames: string list
          HeaderValues: Map<string, string>
          TokenCaptured: bool
          DeprecatedFiles: int
          DeprecatedRequests: int
          DeprecatedFindings: int }

    let scenarioIds = [ "S1"; "S2"; "S3"; "S4"; "S5"; "S6"; "S7" ]

    let chatTokenScenarios = [ "S1"; "S2"; "S5" ]

    [<Literal>]
    let private knownDeltasPath = "bench/scenarios/known-deltas.json"

    let parseEntries (text: string) : Result<KnownDelta list, string> =
        try
            use document = JsonDocument.Parse text
            let root = document.RootElement
            if root.ValueKind <> JsonValueKind.Object then
                Error "known-deltas.json is not an object"
            else
                match BenchJson.intValue (BenchJson.tryProperty "schema_version" root), BenchJson.tryProperty "entries" root with
                | Some 1, Some entries when entries.ValueKind = JsonValueKind.Array ->
                    let parsed = ResizeArray<KnownDelta>()
                    let mutable failure: string option = None
                    for entry in entries.EnumerateArray() do
                        if failure.IsNone then
                            if entry.ValueKind <> JsonValueKind.Object then
                                failure <- Some "a known-deltas entry is not an object"
                            else
                                let id = BenchJson.stringValue (BenchJson.tryProperty "id" entry)
                                let kindText = BenchJson.stringValue (BenchJson.tryProperty "kind" entry)
                                match id, kindText |> Option.bind parseKind with
                                | Some idValue, Some kind ->
                                    parsed.Add(
                                        { Id = idValue
                                          Kind = kind
                                          Headers = BenchJson.stringArray (BenchJson.tryProperty "headers" entry)
                                          Path = BenchJson.stringValue (BenchJson.tryProperty "path" entry)
                                          AppliesTo = BenchJson.stringArray (BenchJson.tryProperty "applies_to" entry) })
                                | None, _ -> failure <- Some "a known-deltas entry is missing id"
                                | _, None -> failure <- Some(sprintf "known-deltas entry %s has an unknown kind" (defaultArg id "?"))
                    match failure with
                    | Some message -> Error message
                    | None -> Ok(List.ofSeq parsed)
                | _ -> Error "known-deltas.json must carry schema_version 1 and an entries array"
        with :? JsonException as error ->
            Error("known-deltas.json parse failed: " + error.Message)

    let loadEntries (root: string) : Result<KnownDelta list, string> =
        let path = Path.Combine(root, "bench", "scenarios", "known-deltas.json")
        if not (File.Exists path) then
            Error("known-deltas.json not found at " + knownDeltasPath)
        else
            parseEntries (File.ReadAllText path)

    let loadParityRows (root: string) : Result<ParityRow list, string> =
        match EvidenceResults.readMarkdown root [ "docs/design/parity-matrix.md" ] with
        | Error message -> Error message
        | Ok documents ->
            match documents.TryFind "docs/design/parity-matrix.md" with
            | None -> Error "parity-matrix.md was not parsed"
            | Some file ->
                let tables =
                    file.Tables
                    |> List.filter (fun table ->
                        table.Header.Length >= 4
                        && String.Equals(table.Header.[0], "Id", StringComparison.Ordinal)
                        && String.Equals(table.Header.[2], "Bytes", StringComparison.Ordinal))
                match tables with
                | [ table ] ->
                    let rows =
                        [ for row in table.Rows do
                              if row.Cells.Length >= 4 then
                                  let idCell = row.Cells.[0]
                                  let id =
                                      match idCell.Codes with
                                      | first :: _ -> first
                                      | [] -> idCell.Text
                                  yield
                                      { Id = id
                                        Bytes = row.Cells.[2].Text
                                        Reason = row.Cells.[3].Text } ]
                    Ok rows
                | [] -> Error "parity-matrix.md has no delta table with an Id/Bytes header"
                | _ -> Error "parity-matrix.md has more than one Id/Bytes delta table"

    let private isTagged (bytes: string) : bool =
        String.Equals(bytes, "upstream", StringComparison.Ordinal)
        || String.Equals(bytes, "client", StringComparison.Ordinal)
        || String.Equals(bytes, "upstream, client", StringComparison.Ordinal)

    let expectedKindFromReason (reason: string) : Result<DeltaKind, string> =
        let has needle = BenchJson.containsOrdinal reason needle
        if has "Entry: exclude" then Ok Exclude
        elif has "normalize key max_tokens <-> max_completion_tokens with equal value" then Ok ChatTokenField
        elif has "Entry: normalize JSON" then Ok NormalizeJson
        elif has "Entry: compare event lists" then Ok CompareEventLists
        elif has "Entry: drop the anthropic-version header from the header-set comparison"
             || has "Entry: drop those headers from the header-set comparison" then Ok DropHeader
        elif has "Entry: exact" then Ok Exact
        elif has "Entry: normalize /error/message" then Ok NormalizeErrorMessage
        else Error "delta row has no recognized Entry clause"

    /// Self-test validation: ids equal tagged parity rows, kinds match each Entry clause, applies_to
    /// names real scenarios, and Chat scenarios normalize only chat-token-field.
    let validate (entries: KnownDelta list) (rows: ParityRow list) : string list =
        let errors = ResizeArray<string>()
        let entryIds = entries |> List.map (fun entry -> entry.Id)
        let duplicateIds = entryIds |> List.countBy id |> List.filter (fun (_, count) -> count > 1) |> List.map fst
        for duplicate in duplicateIds do
            errors.Add(sprintf "duplicate known-deltas id %s" duplicate)
        let tagged = rows |> List.filter (fun row -> isTagged row.Bytes)
        let untaggedInvalid =
            rows
            |> List.filter (fun row ->
                not (isTagged row.Bytes)
                && not (String.Equals(row.Bytes, "none", StringComparison.Ordinal)))
            |> List.map (fun row -> row.Id)
        for id in untaggedInvalid do
            errors.Add(sprintf "delta row %s has an unrecognized Bytes tag" id)
        let taggedIds = tagged |> List.map (fun row -> row.Id) |> Set.ofList
        let knownIds = entryIds |> Set.ofList
        for id in Set.difference taggedIds knownIds do
            errors.Add(sprintf "parity delta row %s is missing from known-deltas.json" id)
        for id in Set.difference knownIds taggedIds do
            errors.Add(sprintf "known-deltas.json id %s is not a delta row tagged upstream or client" id)
        let entryMap = entries |> List.map (fun entry -> entry.Id, entry) |> Map.ofList
        for row in tagged do
            match entryMap.TryFind row.Id, expectedKindFromReason row.Reason with
            | Some entry, Ok expected ->
                if entry.Kind <> expected then
                    errors.Add(
                        sprintf
                            "known-deltas entry %s kind %s does not match parity Entry (%s)"
                            row.Id
                            (kindName entry.Kind)
                            (kindName expected))
            | Some _, Error message -> errors.Add(sprintf "parity delta row %s: %s" row.Id message)
            | None, _ -> ()
        for entry in entries do
            for scenario in entry.AppliesTo do
                if not (List.contains scenario scenarioIds) then
                    errors.Add(sprintf "known-deltas entry %s applies to unknown scenario %s" entry.Id scenario)
            if entry.Kind = Exclude && not entry.AppliesTo.IsEmpty then
                errors.Add(sprintf "exclude entry %s must not list applies_to scenarios" entry.Id)
            if entry.Kind = DropHeader && entry.Headers.IsEmpty then
                errors.Add(sprintf "drop-header entry %s lists no headers" entry.Id)
            if entry.Kind = NormalizeErrorMessage && entry.Path.IsNone then
                errors.Add(sprintf "normalize-error-message entry %s has no path" entry.Id)
        for scenario in chatTokenScenarios do
            let active =
                entries
                |> List.filter (fun entry ->
                    List.contains scenario entry.AppliesTo
                    && entry.Kind <> Exclude
                    && entry.Kind <> DropHeader)
                |> List.map (fun entry -> entry.Id)
            if active <> [ "chat-token-field" ] then
                errors.Add(
                    sprintf "chat scenario %s must normalize only chat-token-field (got %s)" scenario (String.concat ", " active))
        List.ofSeq errors

    let loadScenarios (root: string) : Scenario list =
        let path = Path.Combine(root, "bench", "scenarios", "scenarios.json")
        use document = JsonDocument.Parse(File.ReadAllBytes path)
        let clientPath protocol =
            match protocol with
            | "openai-chat" -> "/chat/completions"
            | "anthropic-messages" -> "/v1/messages"
            | "openai-responses" -> "/v1/responses"
            | other -> failwithf "unknown client protocol in scenarios.json: %s" other
        let upstreamPath wire =
            match wire with
            | "copilot-chat" -> "/chat/completions"
            | "copilot-messages" -> "/v1/messages"
            | "copilot-responses" -> "/responses"
            | other -> failwithf "unknown upstream wire in scenarios.json: %s" other
        let required (name: string) (element: JsonElement) =
            match element.GetProperty(name).GetString() with
            | null -> failwithf "scenarios.json field %s is empty" name
            | text -> text
        [ for entry in document.RootElement.GetProperty("scenarios").EnumerateArray() do
              let id = required "id" entry
              let protocol = required "client_protocol" entry
              let wire = required "upstream_wire" entry
              let mode = required "mode" entry
              let request = required "request" entry
              yield
                  { Id = id
                    ClientProtocol = protocol
                    UpstreamWire = wire
                    Mode = mode
                    RequestPath = Path.Combine(root, "bench", "scenarios", request)
                    ClientPath = clientPath protocol
                    UpstreamPath = upstreamPath wire } ]

    let private perRequestHeaders =
        set [ "x-request-id"
              "x-interaction-id"
              "x-client-machine-id"
              "x-client-session-id"
              "x-client-request-id"
              "x-client-agent-id"
              "x-client-agent-task-id"
              "x-client-agent-session-id"
              "x-client-agent-subagent-id" ]

    /// HTTP-stack defaults that differ between Node/Bun fetch and Kestrel's HttpClient (Undici adds
    /// accept-language/sec-fetch-mode; Bun adds a different subset). They are transport headers, not
    /// Copilot protocol headers, and carry no semantic field the fairness rules compare.
    let private transportHeaders =
        set [ "accept"
              "accept-encoding"
              "accept-language"
              "connection"
              "content-length"
              "host"
              "sec-fetch-mode"
              "transfer-encoding"
              "user-agent" ]

    let private headerNames (record: JsonElement) : string list =
        match BenchJson.tryProperty "headers" record with
        | Some element when element.ValueKind = JsonValueKind.Array ->
            [ for item in element.EnumerateArray() do
                  if item.ValueKind = JsonValueKind.String then
                      match item.GetString() with
                      | null -> ()
                      | name -> yield name ]
        | _ -> []

    let private headerValues (record: JsonElement) : Map<string, string> =
        match BenchJson.tryProperty "headerValues" record with
        | Some element when element.ValueKind = JsonValueKind.Object ->
            [ for property in element.EnumerateObject() do
                  if property.Value.ValueKind = JsonValueKind.String then
                      match property.Value.GetString() with
                      | null -> ()
                      | value -> yield property.Name, value ]
            |> Map.ofList
        | _ -> Map.empty

    let private sendRequest (port: int) (scenario: Scenario) : int * byte[] =
        use client = new HttpClient()
        client.Timeout <- TimeSpan.FromSeconds(60.0)
        use content = new ByteArrayContent(File.ReadAllBytes scenario.RequestPath)
        content.Headers.ContentType <- MediaTypeHeaderValue("application/json")
        use request = new HttpRequestMessage(HttpMethod.Post, sprintf "http://127.0.0.1:%d%s" port scenario.ClientPath)
        request.Content <- content
        use response = client.SendAsync(request).GetAwaiter().GetResult()
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        int response.StatusCode, bytes

    let private bodySnippet (bytes: byte[]) : string =
        let builder = StringBuilder()
        use reader = new StringReader(Encoding.UTF8.GetString bytes)
        let mutable code = reader.Read()
        while code >= 0 && builder.Length < 300 do
            let character = char code
            builder.Append(if character = '\r' || character = '\n' then ' ' else character) |> ignore
            code <- reader.Read()
        builder.ToString()

    let runTarget
        (root: string)
        (artifacts: BenchProcesses.BenchArtifacts)
        (scenario: Scenario)
        (target: BenchProcesses.Target)
        : Result<TargetCapture, string> =
        let runDirectory = Path.Combine(Path.GetTempPath(), "ghcp-bench-eq-" + Guid.NewGuid().ToString("N"))
        Directory.CreateDirectory runDirectory |> ignore
        let mutable mock: BenchProcesses.MockProcess option = None
        let mutable proxy: Proc.ChildProcess option = None
        try
            try
                let isolation = BenchProcesses.createIsolation runDirectory 32
                let frontPort = Proc.findFreePort ()
                let tlsDirectory = Path.Combine(runDirectory, "tls")
                let scenariosDirectory = Path.Combine(root, "bench", "scenarios")
                let mockProcess =
                    BenchProcesses.startMock root artifacts.Mock scenariosDirectory runDirectory tlsDirectory frontPort true false 0
                mock <- Some mockProcess
                let proxyPort = Proc.findFreePort ()
                let proxyProcess =
                    BenchProcesses.startProxy root artifacts.Ghcp target isolation mockProcess.CaPath frontPort proxyPort false false
                proxy <- Some proxyProcess
                let status, clientBytes = sendRequest proxyPort scenario
                BenchProcesses.stopProxy proxyProcess
                proxy <- None
                BenchProcesses.stopMock mockProcess
                mock <- None
                let records =
                    let files =
                        Directory.EnumerateFiles(mockProcess.CaptureDirectory, "requests-*.jsonl")
                        |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
                        |> Seq.toList
                    [ for file in files do
                          for document in BenchJson.readJsonLines file -> document ]
                try
                    let tokenCaptured =
                        records
                        |> List.exists (fun document ->
                            BenchJson.stringValue (BenchJson.tryProperty "path" document.RootElement)
                            |> Option.exists (fun path -> String.Equals(path, "/copilot_internal/v2/token", StringComparison.Ordinal)))
                    let generative =
                        records
                        |> List.tryFind (fun document ->
                            BenchJson.stringValue (BenchJson.tryProperty "path" document.RootElement)
                            |> Option.exists (fun path -> String.Equals(path, scenario.UpstreamPath, StringComparison.Ordinal)))
                    match generative with
                    | None ->
                        let paths =
                            records
                            |> List.choose (fun document ->
                                BenchJson.stringValue (BenchJson.tryProperty "path" document.RootElement))
                            |> List.distinct
                        Error(
                            sprintf
                                "%s %s: mock captured no %s request (status %d, captured %s)"
                                scenario.Id
                                (BenchProcesses.targetName target)
                                scenario.UpstreamPath
                                status
                                (String.concat "," paths)
                                + (if status = 200 then "" else "; client body: " + bodySnippet clientBytes))
                    | Some document ->
                        let rootElement = document.RootElement
                        let body =
                            BenchJson.stringValue (BenchJson.tryProperty "body" rootElement)
                            |> Option.defaultValue ""
                        let scan = DeprecatedFieldGuard.scanCaptures mockProcess.CaptureDirectory
                        Ok
                            { Target = target
                              Status = status
                              ClientBytes = clientBytes
                              UpstreamBody = body
                              HeaderNames = headerNames rootElement
                              HeaderValues = headerValues rootElement
                              TokenCaptured = tokenCaptured
                              DeprecatedFiles = scan.Files
                              DeprecatedRequests = scan.Requests
                              DeprecatedFindings = scan.Findings.Length }
                finally
                    for document in records do
                        document.Dispose()
            with ex ->
                Error(sprintf "%s %s: %s" scenario.Id (BenchProcesses.targetName target) ex.Message)
        finally
            match proxy with
            | Some child -> BenchProcesses.stopProxy child
            | None -> ()
            match mock with
            | Some mockValue -> BenchProcesses.stopMock mockValue
            | None -> ()
            try
                if Directory.Exists runDirectory then
                    Directory.Delete(runDirectory, recursive = true)
            with _ ->
                ()

    let private compareCaptures
        (entries: KnownDelta list)
        (scenario: Scenario)
        (reference: TargetCapture)
        (other: TargetCapture)
        : string list =
        let failures = ResizeArray<string>()
        let active =
            entries |> List.filter (fun entry -> List.contains scenario.Id entry.AppliesTo)
        let chatToken = active |> List.exists (fun entry -> entry.Kind = ChatTokenField)
        let droppedHeaders =
            entries
            |> List.filter (fun entry -> entry.Kind = DropHeader)
            |> List.collect (fun entry -> entry.Headers)
            |> Set.ofList
        let clientOptions: BenchJson.CompareOptions =
            { ChatTokenField = false
              StripStampMarkers = true }
        let upstreamOptions: BenchJson.CompareOptions =
            { ChatTokenField = chatToken
              StripStampMarkers = true }
        if reference.Status <> other.Status then
            failures.Add(sprintf "status %d vs %d" reference.Status other.Status)
        if String.Equals(scenario.Mode, "stream", StringComparison.Ordinal) then
            match BenchJson.compareSseBytes clientOptions reference.ClientBytes other.ClientBytes with
            | Ok() -> ()
            | Error message -> failures.Add("client stream: " + message)
        else
            match BenchJson.compareJsonBytes clientOptions reference.ClientBytes other.ClientBytes with
            | Ok() -> ()
            | Error message -> failures.Add("client body: " + message)
        match BenchJson.compareJsonText upstreamOptions reference.UpstreamBody other.UpstreamBody with
        | Ok() -> ()
        | Error message -> failures.Add("upstream body: " + message)
        let comparedNames (capture: TargetCapture) =
            capture.HeaderNames
            |> Set.ofList
            |> Set.filter (fun name ->
                not (perRequestHeaders.Contains name)
                && not (transportHeaders.Contains name)
                && not (droppedHeaders.Contains name))
        let referenceNames = comparedNames reference
        let otherNames = comparedNames other
        if referenceNames <> otherNames then
            let missing = Set.difference referenceNames otherNames |> String.concat ","
            let extra = Set.difference otherNames referenceNames |> String.concat ","
            failures.Add(sprintf "upstream header names differ (missing %s; extra %s)" missing extra)
        let comparedValues (capture: TargetCapture) =
            capture.HeaderValues
            |> Map.filter (fun name _ ->
                not (perRequestHeaders.Contains name)
                && not (transportHeaders.Contains name)
                && not (droppedHeaders.Contains name))
        let referenceValues = comparedValues reference
        let otherValues = comparedValues other
        let keys =
            Set.union (referenceValues |> Map.keys |> Set.ofSeq) (otherValues |> Map.keys |> Set.ofSeq)
        for name in keys do
            let left = Map.tryFind name referenceValues
            let right = Map.tryFind name otherValues
            if left <> right then
                failures.Add(
                    sprintf "upstream header value %s differs (%A vs %A)" name left right)
        if not reference.TokenCaptured then
            failures.Add(sprintf "%s did not capture the token exchange through the TLS front" (BenchProcesses.targetName reference.Target))
        if not other.TokenCaptured then
            failures.Add(sprintf "%s did not capture the token exchange through the TLS front" (BenchProcesses.targetName other.Target))
        List.ofSeq failures

    let run (root: string) (scenarioArgument: string option) (jsonPath: string option) (skipPublish: bool) : int =
        let requested =
            match scenarioArgument with
            | None
            | Some "all" -> scenarioIds
            | Some value ->
                if List.contains value scenarioIds then [ value ]
                else failwithf "bench equivalence expects S1..S7 or all (got %s)" value
        let entries =
            match loadEntries root with
            | Ok value -> value
            | Error message -> failwith message
        let parity =
            match loadParityRows root with
            | Ok value -> value
            | Error message -> failwith message
        let deltaErrors = validate entries parity
        if not deltaErrors.IsEmpty then
            for error in deltaErrors do
                Console.Error.WriteLine("known-deltas: " + error)
            1
        elif not (BenchBaseline.isInstalled root) then
            Console.Error.WriteLine("bench equivalence: ghc-proxy baseline is not installed; run `build.fsx bench baseline-setup`")
            1
        else
            let artifacts = BenchProcesses.loadArtifacts root skipPublish
            let scenarios =
                loadScenarios root
                |> List.filter (fun scenario -> List.contains scenario.Id requested)
                |> List.sortBy (fun scenario -> scenario.Id)
            let versions = BenchProcesses.runtimeVersions root
            let bunAvailable = Map.containsKey "bun" versions
            let mutable allOk = true
            let report = ResizeArray<string * bool * string list>()
            for scenario in scenarios do
                let results = ResizeArray<BenchProcesses.Target * TargetCapture>()
                let messages = ResizeArray<string>()
                let captureTarget target =
                    match runTarget root artifacts scenario target with
                    | Ok capture -> results.Add(target, capture)
                    | Error message ->
                        if target = BenchProcesses.Bun then
                            messages.Add("bun: n/a (" + message + ")")
                        else
                            allOk <- false
                            messages.Add(sprintf "%s: FAIL (%s)" (BenchProcesses.targetName target) message)
                captureTarget BenchProcesses.Ghcp
                captureTarget BenchProcesses.Node
                if bunAvailable then
                    captureTarget BenchProcesses.Bun
                else
                    messages.Add("bun: n/a (bun not installed)")
                let reference = results |> Seq.tryFind (fun (target, _) -> target = BenchProcesses.Ghcp) |> Option.map snd
                match reference with
                | Some ghcpCapture ->
                    if ghcpCapture.Status <> 200 then
                        allOk <- false
                        messages.Add(sprintf "ghcp status %d" ghcpCapture.Status)
                    if ghcpCapture.DeprecatedFindings <> 0 || ghcpCapture.DeprecatedRequests < 1 then
                        allOk <- false
                        messages.Add(
                            sprintf "ghcp deprecated-field-guard findings=%d requests=%d" ghcpCapture.DeprecatedFindings ghcpCapture.DeprecatedRequests)
                    for (target, capture) in results do
                        if target <> BenchProcesses.Ghcp then
                            let failures = compareCaptures entries scenario ghcpCapture capture
                            if failures.IsEmpty then
                                messages.Add(sprintf "%s: matches (equivalent)" (BenchProcesses.targetName target))
                            else
                                allOk <- false
                                for failure in failures do
                                    messages.Add(sprintf "%s: FAIL %s" (BenchProcesses.targetName target) failure)
                        else
                            messages.Add "ghcp: reference"
                | None -> allOk <- false
                let ok =
                    not (messages |> Seq.exists (fun line -> BenchJson.containsOrdinal line "FAIL"))
                Console.Out.WriteLine(sprintf "%s: %s" scenario.Id (if ok then "PASS" else "FAIL"))
                for line in messages do
                    Console.Out.WriteLine("  " + line)
                report.Add(scenario.Id, ok, List.ofSeq messages)
            if jsonPath.IsSome then
                let path = jsonPath.Value
                let directory = Path.GetDirectoryName(Path.GetFullPath path)
                if not (String.IsNullOrEmpty directory) then
                    Directory.CreateDirectory directory |> ignore
                use stream = File.Create path
                use writer = new Utf8JsonWriter(stream)
                writer.WriteStartObject()
                writer.WriteNumber("schema_version", 1)
                writer.WriteBoolean("ok", allOk)
                writer.WriteStartArray("scenarios")
                for (id, ok, messages) in report do
                    writer.WriteStartObject()
                    writer.WriteString("id", id)
                    writer.WriteBoolean("ok", ok)
                    writer.WriteStartArray("messages")
                    for message in messages do
                        writer.WriteStringValue message
                    writer.WriteEndArray()
                    writer.WriteEndObject()
                writer.WriteEndArray()
                writer.WriteEndObject()
                writer.Flush()
            Console.Out.WriteLine(if allOk then "BENCH-EQUIVALENCE: PASS" else "BENCH-EQUIVALENCE: FAIL")
            if allOk then 0 else 1
