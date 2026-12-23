namespace Ghcp.Harness

/// Decision 15 (canonical-ir.md section 4). `.harness/deprecated-fields.json` lists, per upstream wire,
/// every field the current official reference marks deprecated together with its action. A listed field
/// never reaches the wire, so the guard scans the checked-in expected-upstream fixtures (default mode)
/// and the mock JSONL captures (`--captures <dir>`) and reports any occurrence. Zero scanned files is a
/// finding: a guard that scanned nothing proved nothing.
module DeprecatedFieldGuard =

    open System
    open System.Buffers
    open System.Buffers.Text
    open System.Collections.Generic
    open System.IO
    open System.Text
    open System.Text.Json

    type DeprecatedFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    type DeprecatedRule =
        { Id: string
          Wire: string
          Path: string
          Value: string option
          Action: string
          Mapping: string }

    type CaptureScan =
        { Files: int
          Requests: int
          Findings: DeprecatedFinding list }

    type FixtureScan =
        { Files: int
          Findings: DeprecatedFinding list }

    let private allowedActions = set [ "upgrade"; "drop+count"; "400" ]

    /// Product request and fixture parsing allow JSON nesting up to 1024 levels; the guard follows the
    /// same contract instead of JsonDocument's default 64 so a valid deep tool schema is not flagged.
    let private documentOptions : JsonDocumentOptions =
        let mutable options = JsonDocumentOptions()
        options.MaxDepth <- 1024
        options

    let private readerOptions : JsonReaderOptions =
        let mutable options = JsonReaderOptions()
        options.MaxDepth <- 1024
        options

    [<Literal>]
    let private ListFile = ".harness/deprecated-fields.json"

    /// The wires the list may name; `<wire>` is also the file-name suffix fixtures declare.
    let wires : string list = [ "chat"; "responses"; "messages" ]

    let format (finding: DeprecatedFinding) : string =
        sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message

    let private invalid (message: string) : DeprecatedFinding =
        { Rule = "DEPRECATED.list-invalid"
          Path = ListFile
          Line = 0
          Message = message }

    /// The list is repository configuration, not per-tree data, so it always resolves from the harness
    /// repository root. A captures directory outside the repository still checks against the real list.
    let private listPath () : string =
        Path.Combine(Repo.repoRoot (), ".harness", "deprecated-fields.json")

    let private stringProperty (element: JsonElement) (name: string) : string option =
        match element.ValueKind with
        | JsonValueKind.Object ->
            match element.TryGetProperty name with
            | true, value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
            | _ -> None
        | _ -> None

    let private optionalStringProperty (element: JsonElement) (name: string) : Result<string option, string> =
        if element.ValueKind <> JsonValueKind.Object then
            Ok None
        else
            match element.TryGetProperty name with
            | false, _ -> Ok None
            | true, value when value.ValueKind = JsonValueKind.String -> Ok(Some(value.GetString()))
            | true, value when value.ValueKind = JsonValueKind.Null -> Ok None
            | true, _ -> Error name

    /// The list's path grammar is `member[*].member`, with one optional wildcard per member.
    let private parseRulePath (path: string) : string list option =
        let input = ReadOnlySequence<byte>(Encoding.UTF8.GetBytes path)
        let delimiters = ReadOnlySpan<byte>([| byte '.'; byte '['; byte ']' |])
        let mutable tokenizer = SequenceReader<byte>(input)
        let mutable reversed = []
        let mutable complete = false
        let mutable valid = true

        while valid && not complete do
            let mutable memberBytes = ReadOnlySpan<byte>()
            let delimited = tokenizer.TryReadToAny(&memberBytes, delimiters, false)
            let name = Encoding.UTF8.GetString(if delimited then memberBytes else tokenizer.UnreadSpan)

            if String.IsNullOrWhiteSpace name then
                valid <- false
            elif delimited && tokenizer.IsNext(byte '[', true) then
                if tokenizer.IsNext(byte '*', true) && tokenizer.IsNext(byte ']', true) then
                    reversed <- "*" :: name :: reversed
                    complete <- tokenizer.End
                    valid <- complete || tokenizer.IsNext(byte '.', true)
                else
                    valid <- false
            elif name = "*" then
                valid <- false
            else
                reversed <- name :: reversed
                complete <- not delimited
                valid <- complete || tokenizer.IsNext(byte '.', true)

        if valid then Some(List.rev reversed) else None

    /// Mirrors the product's `JsonWireString.Decode`: STJ accepts a lone surrogate escape while
    /// parsing but refuses to unescape it, while the rewriter preserves the UTF-16 code unit as the key.
    let private decodeEscapedProperty (input: byte array) (reader: byref<Utf8JsonReader>) : string =
        let token = ReadOnlyMemory<byte>(input, int reader.TokenStartIndex + 1, reader.ValueSpan.Length)
        let mutable tokenizer = SequenceReader<byte>(ReadOnlySequence<byte>(token))
        let decoded = StringBuilder(token.Length)
        let mutable text = ReadOnlySpan<byte>()

        while tokenizer.TryReadTo(&text, byte '\\', true) do
            if not text.IsEmpty then
                decoded.Append(Encoding.UTF8.GetString text) |> ignore

            // STJ has already checked the escape syntax. Decode exactly one escaped UTF-16
            // code unit, without requiring a high/low surrogate pair as GetString does.
            let mutable escaped = 0uy
            tokenizer.TryRead(&escaped) |> ignore

            let current =
                match char escaped with
                | 'u' ->
                    let mutable codeUnit = 0us
                    let mutable consumed = 0
                    Utf8Parser.TryParse(tokenizer.UnreadSpan.Slice(0, 4), &codeUnit, &consumed, 'X') |> ignore
                    tokenizer.Advance 4L
                    char codeUnit
                | 'b' -> '\b'
                | 'f' -> '\f'
                | 'n' -> '\n'
                | 'r' -> '\r'
                | 't' -> '\t'
                | other -> other

            decoded.Append current |> ignore

        if not tokenizer.End then
            decoded.Append(Encoding.UTF8.GetString tokenizer.UnreadSpan) |> ignore

        decoded.ToString()

    /// True when any object in the document repeats a property name, comparing decoded names with
    /// the product's lone-surrogate semantics so `\uD800` stays a key. Only the fact is reported so
    /// dynamic request body keys never leak into diagnostics.
    let private hasDuplicateProperty (json: string) : bool =
        let input = Encoding.UTF8.GetBytes json
        let mutable reader = Utf8JsonReader(input, readerOptions)
        let scopes = ResizeArray<HashSet<string>>()
        let mutable duplicate = false

        while not duplicate && reader.Read() do
            match reader.TokenType with
            | JsonTokenType.StartObject ->
                scopes.Add(HashSet<string>(StringComparer.Ordinal))
            | JsonTokenType.EndObject -> scopes.RemoveAt(scopes.Count - 1)
            | JsonTokenType.PropertyName when scopes.Count > 0 ->
                let name =
                    try
                        reader.GetString()
                    with
                    | :? InvalidOperationException when reader.ValueIsEscaped ->
                        decodeEscapedProperty input &reader

                if not (scopes.[scopes.Count - 1].Add name) then
                    duplicate <- true
            | _ -> ()

        duplicate

    let private readListFrom (path: string) : Result<(DeprecatedRule * string list) list, DeprecatedFinding> =
        if not (File.Exists path) then
            Error
                { Rule = "DEPRECATED.list-missing"
                  Path = ListFile
                  Line = 0
                  Message = "the per-wire deprecated-field list is missing, so no field was checked" }
        else
            try
                let text = File.ReadAllText path
                use document = JsonDocument.Parse(text, documentOptions)

                if document.RootElement.ValueKind <> JsonValueKind.Object then
                    Error(invalid "the list root is not a JSON object")
                elif hasDuplicateProperty text then
                    Error(invalid "the list repeats a property name")
                else
                    let rules = ResizeArray<DeprecatedRule * string list>()
                    let ids = HashSet<string>(StringComparer.Ordinal)
                    let mutable problem = None

                    let report message =
                        problem <- problem |> Option.orElse (Some message)

                    match document.RootElement.TryGetProperty "wires" with
                    | true, wiresElement when wiresElement.ValueKind = JsonValueKind.Object ->
                        for wire in wires do
                            match wiresElement.TryGetProperty wire with
                            | true, entries when entries.ValueKind = JsonValueKind.Array ->
                                for entry in entries.EnumerateArray() do
                                    match stringProperty entry "id", stringProperty entry "path", stringProperty entry "action" with
                                    | Some id, Some entryPath, Some action ->
                                        let valueResult = optionalStringProperty entry "value"
                                        let mappingResult = optionalStringProperty entry "mapping"

                                        if String.IsNullOrWhiteSpace id
                                           || String.IsNullOrWhiteSpace entryPath
                                           || String.IsNullOrWhiteSpace action then
                                            report (sprintf "a %s entry has a blank id, path or action" wire)
                                        elif not (Set.contains action allowedActions) then
                                            report (
                                                sprintf
                                                    "a %s entry has an invalid action '%s' (expected upgrade, drop+count or 400)"
                                                    wire
                                                    action
                                            )
                                        else
                                            match parseRulePath entryPath, valueResult, mappingResult with
                                            | None, _, _ ->
                                                report (sprintf "a %s entry has a malformed path '%s'" wire entryPath)
                                            | _, Error field, _
                                            | _, _, Error field ->
                                                report (sprintf "a %s entry has a non-string %s" wire field)
                                            | Some segments, Ok value, Ok mapping ->
                                                if not (ids.Add id) then
                                                    report (sprintf "the list repeats rule id '%s'" id)
                                                else
                                                    rules.Add(
                                                        { Id = id
                                                          Wire = wire
                                                          Path = entryPath
                                                          Value = value
                                                          Action = action
                                                          Mapping = Option.defaultValue "" mapping },
                                                        segments
                                                    )
                                    | _ -> report (sprintf "a %s entry has no id, path or action" wire)
                            | _ -> report (sprintf "wires.%s is missing or is not an array" wire)
                    | _ -> report "wires is missing or is not an object"

                    match problem with
                    | Some message -> Error(invalid message)
                    | None when rules.Count = 0 -> Error(invalid "the list has no entries, so no field was checked")
                    | None -> Ok(List.ofSeq rules)
            with _ ->
                Error(invalid "the list is not valid JSON")

    let private readList () : Result<(DeprecatedRule * string list) list, DeprecatedFinding> =
        readListFrom (listPath ())

    /// `<field>` and `<object>[*].<field>` (including repeated `[*]` segments); `*` matches every element
    /// of an array.
    let rec private walk (element: JsonElement) (segments: string list) (prefix: string) : (string * JsonElement) list =
        match segments with
        | [] -> [ (prefix, element) ]
        | segment :: rest ->
            match segment with
            | "*" when element.ValueKind = JsonValueKind.Array ->
                element.EnumerateArray()
                |> Seq.mapi (fun index item -> walk item rest (sprintf "%s[%d]" prefix index))
                |> Seq.concat
                |> List.ofSeq
            | _ when element.ValueKind = JsonValueKind.Object ->
                match element.TryGetProperty segment with
                | true, value ->
                    let child = if prefix.Length = 0 then segment else prefix + "." + segment
                    walk value rest child
                | _ -> []
            | _ -> []

    let private describe (rule: DeprecatedRule) (jsonPath: string) : string =
        let action =
            if rule.Mapping.Length = 0 then
                rule.Action
            else
                sprintf "%s -> %s" rule.Action rule.Mapping

        sprintf "%s is on the %s deprecated-field list (%s); action %s" jsonPath rule.Wire rule.Id action

    let private documentFindings
        (rules: (DeprecatedRule * string list) list)
        (wire: string)
        (relativePath: string)
        (line: int)
        (root: JsonElement)
        : DeprecatedFinding list =
        rules
        |> List.filter (fun (rule, _) -> rule.Wire = wire)
        |> List.collect (fun (rule, segments) ->
            walk root segments ""
            |> List.filter (fun (_, value) ->
                match rule.Value with
                | None -> true
                | Some expected -> value.ValueKind = JsonValueKind.String && value.GetString() = expected)
            |> List.map (fun (jsonPath, _) ->
                { Rule = "DEPRECATED.listed-field"
                  Path = relativePath
                  Line = line
                  Message = describe rule jsonPath }))

    let private pathSegmentEquals expected actual = String.Equals(expected, actual, StringComparison.OrdinalIgnoreCase)

    let private buildOutput = HashSet<string>([ "bin"; "obj"; "artifacts"; "TestResults"; "node_modules" ], StringComparer.OrdinalIgnoreCase)

    let rec private hasOracleMarker (name: string) : bool =
        let stem = Path.GetFileNameWithoutExtension name
        stem <> name && (pathSegmentEquals ".oracle" (Path.GetExtension stem) || hasOracleMarker stem)

    /// Fixture paths declare their upstream wire in one of two strict shapes: `tests/**/Fixtures/**/<case>.out.<wire>.json`
    /// or `bench/scenarios/**/upstream.<wire>.json`. Oracle files never declare the wire the proxy sends.
    let private wireOfFixturePath (relative: string) : string option =
        let name = Path.GetFileName relative
        let stem = Path.GetFileNameWithoutExtension name

        if not (pathSegmentEquals ".json" (Path.GetExtension name)) then
            None
        else
            let wireExtension = Path.GetExtension stem

            match wires |> List.tryFind (fun wire -> pathSegmentEquals ("." + wire) wireExtension) with
            | Some wire ->
                let root, directories = MockCaptures.pathParts (Path.GetDirectoryName relative)

                if root <> "" || List.exists buildOutput.Contains directories || hasOracleMarker name then
                    None
                else
                    let fixtureName = Path.GetFileNameWithoutExtension stem

                    match directories with
                    | tests :: rest when pathSegmentEquals "tests" tests && List.exists (pathSegmentEquals "Fixtures") rest ->
                        if pathSegmentEquals ".out" (Path.GetExtension fixtureName) then Some wire else None
                    | bench :: scenarios :: _ when pathSegmentEquals "bench" bench && pathSegmentEquals "scenarios" scenarios ->
                        if pathSegmentEquals "upstream" fixtureName then Some wire else None
                    | _ -> None
            | None -> None

    /// Fixture mode scope for an explicit file list, as `(wire, repository relative path)`. The list
    /// comes from `git ls-files` for real repository scans and from the fixture tree for self-tests.
    let fixtureFilesFrom (files: string list) : (string * string) list =
        files
        |> List.choose (fun relative ->
            match wireOfFixturePath relative with
            | Some wire -> Some(wire, relative)
            | None -> None)
        |> List.sortBy snd

    /// Fixture mode scope: the git-tracked expected-upstream files of the worktree, as
    /// `(wire, repository relative path)`.
    let fixtureFiles (root: string) : (string * string) list =
        fixtureFilesFrom (Repo.trackedFiles root)

    let private kindName (kind: JsonValueKind) : string =
        match kind with
        | JsonValueKind.Object -> "object"
        | JsonValueKind.Array -> "array"
        | JsonValueKind.String -> "string"
        | JsonValueKind.Number -> "number"
        | JsonValueKind.True
        | JsonValueKind.False -> "boolean"
        | JsonValueKind.Null -> "null"
        | _ -> "unknown"

    /// Generative request bodies and expected-upstream fixtures must be JSON objects with unique
    /// property names; the caller reports the reason and does not count the request as checked.
    let private structureProblem (json: string) (root: JsonElement) : string option =
        if root.ValueKind <> JsonValueKind.Object then
            Some(sprintf "the JSON root is %s, not an object" (kindName root.ValueKind))
        elif hasDuplicateProperty json then
            Some "the JSON document repeats a property name"
        else
            None

    let private fileFindings (rules: (DeprecatedRule * string list) list) (wire: string) (root: string) (relativePath: string) =
        try
            let text = File.ReadAllText(Path.Combine(root, relativePath))
            use document = JsonDocument.Parse(text, documentOptions)

            match structureProblem text document.RootElement with
            | Some reason ->
                [ { Rule = "DEPRECATED.file-invalid"
                    Path = relativePath
                    Line = 0
                    Message = "expected-upstream file is not a valid JSON object: " + reason } ]
            | None -> documentFindings rules wire relativePath 0 document.RootElement
        with _ ->
            [ { Rule = "DEPRECATED.file-invalid"
                Path = relativePath
                Line = 0
                Message = "expected-upstream file is not a JSON document" } ]

    let private noFiles (scope: string) : DeprecatedFinding =
        { Rule = "DEPRECATED.no-files"
          Path = scope
          Line = 0
          Message = "scanned no files, so the guard proved nothing" }

    let private scanFixtureFiles (root: string) (files: (string * string) list) : FixtureScan =
        match readList () with
        | Error finding -> { Files = 0; Findings = [ finding ] }
        | Ok rules ->
            if files.IsEmpty then
                { Files = 0
                  Findings = [ noFiles "tests/**/Fixtures/**/*.out.<wire>.json; bench/scenarios/**/upstream.<wire>.json" ] }
            else
                { Files = files.Length
                  Findings = files |> List.collect (fun (wire, relative) -> fileFindings rules wire root relative) }

    /// Default mode: every git-tracked expected-upstream fixture.
    let scan (root: string) : FixtureScan =
        scanFixtureFiles root (fixtureFiles root)

    /// Fixture mode over an explicit file list, used by self-tests on fixture and temp trees.
    let scanWith (root: string) (files: string list) : FixtureScan =
        scanFixtureFiles root (fixtureFilesFrom files)

    /// The wire a captured upstream request went to, from its path; None for every non-generative endpoint.
    let private wireOfRequestPath (path: string) : string option =
        // Supply only a fixed authority; the raw target is data. Do not decode percent escapes,
        // trim whitespace or turn backslashes into route separators when removing the query.
        let mutable options = UriCreationOptions(DangerousDisablePathAndQueryCanonicalization = true)

        match Uri.TryCreate("http://capture.invalid/_" + path, &options) with
        | true, target ->
            let segments = target.Segments

            match Array.tryLast segments with
            | Some "completions" when segments.Length >= 2 && segments.[segments.Length - 2] = "chat/" -> Some "chat"
            | Some "responses" -> Some "responses"
            | Some "input_tokens" when segments.Length >= 2 && segments.[segments.Length - 2] = "responses/" -> Some "responses"
            | Some "messages" -> Some "messages"
            | _ -> None
        | _ -> None

    type CaptureSourceScan =
        { Name: string
          Files: int
          Requests: int }

    type CaptureScopesScan =
        { Sources: CaptureSourceScan list
          Files: int
          Requests: int
          Findings: DeprecatedFinding list }

    let private recordProblem (json: string) (root: JsonElement) : string option =
        if root.ValueKind <> JsonValueKind.Object then
            Some "a captured request record is not a JSON object"
        elif hasDuplicateProperty json then
            Some "a captured request record repeats a property name"
        else
            None

    type CaptureCoverage =
        { Ok: bool
          Missing: string list
          Detail: string
          Scope: string }

    /// Shared per-source coverage judgment for the gate captures check and its self-tests: every named
    /// source must contribute at least one capture file and one counted generative upstream request.
    let evaluateCaptureCoverage (scan: CaptureScopesScan) : CaptureCoverage =
        let detail =
            scan.Sources
            |> List.map (fun source ->
                sprintf "%s %d capture files, %d upstream requests >= 1" source.Name source.Files source.Requests)
            |> String.concat ", "

        let missing =
            scan.Sources
            |> List.choose (fun source ->
                if source.Files < 1 || source.Requests < 1 then
                    Some source.Name
                else
                    None)

        { Ok = missing.IsEmpty
          Missing = missing
          Detail = detail
          Scope = sprintf "%d capture files, %d upstream requests (%s)" scan.Files scan.Requests detail }

    /// Split a UTF-8 JSONL capture file into physical lines via `SequenceReader<byte>` (the same BCL
    /// tokenizer used for `parseRulePath` and `decodeEscapedProperty`), stripping an optional UTF-8 BOM
    /// on line 1 so a malformed JSON record cannot swallow the next record.
    let private readUtf8PhysicalLines (filePath: string) : string list =
        let raw = File.ReadAllBytes filePath
        let lines = ResizeArray<string>()
        let mutable reader = SequenceReader<byte>(ReadOnlySequence<byte>(raw))
        let bom = ReadOnlySpan<byte>([| 0xEFuy; 0xBBuy; 0xBFuy |])
        reader.IsNext(bom, true) |> ignore
        let mutable span = ReadOnlySpan<byte>()

        while reader.TryReadTo(&span, 10uy, true) do
            let trimmed =
                let mutable lineReader = SequenceReader<byte>(ReadOnlySequence<byte>(span.ToArray()))
                let mutable body = ReadOnlySpan<byte>()
                if lineReader.TryReadTo(&body, 13uy, false) && lineReader.Remaining = 1L then body
                else span
            lines.Add(Encoding.UTF8.GetString trimmed)

        if not reader.End then
            let tail = reader.UnreadSpan
            let trimmed =
                let mutable lineReader = SequenceReader<byte>(ReadOnlySequence<byte>(tail.ToArray()))
                let mutable body = ReadOnlySpan<byte>()
                if lineReader.TryReadTo(&body, 13uy, false) && lineReader.Remaining = 1L then body
                else tail
            lines.Add(Encoding.UTF8.GetString trimmed)

        List.ofSeq lines

    let private scanCaptureScopesFrom
        (rulesResult: Result<(DeprecatedRule * string list) list, DeprecatedFinding>)
        (baseDirectory: string)
        (sources: (string * string) list)
        : CaptureScopesScan =
        match rulesResult with
        | Error finding ->
            { Sources =
                sources
                |> List.map (fun (name, _) -> { Name = name; Files = 0; Requests = 0 })
              Files = 0
              Requests = 0
              Findings = [ finding ] }
        | Ok rules ->
            let findings = ResizeArray<DeprecatedFinding>()
            let sourceResults = ResizeArray<CaptureSourceScan>()
            let mutable totalFiles = 0
            let mutable totalRequests = 0
            let baseFullPath = Path.GetFullPath baseDirectory

            for name, directory in sources do
                let files =
                    if Directory.Exists directory then
                        Directory.EnumerateFiles(directory, "requests-*.jsonl", SearchOption.AllDirectories)
                        |> Seq.sort
                        |> List.ofSeq
                    else
                        []

                totalFiles <- totalFiles + files.Length
                let mutable requests = 0

                for file in files do
                    let relativeName =
                        Path.GetRelativePath(baseFullPath, Path.GetFullPath file) |> MockCaptures.displayPath

                    // Use physical lines so a malformed JSON record cannot swallow the next record.
                    let mutable lineNumber = 0

                    for line in readUtf8PhysicalLines file do
                        lineNumber <- lineNumber + 1

                        if not (String.IsNullOrWhiteSpace line) then
                            let record =
                                try
                                    Some(JsonDocument.Parse(line, documentOptions))
                                with _ ->
                                    findings.Add
                                        { Rule = "DEPRECATED.capture-record"
                                          Path = relativeName
                                          Line = lineNumber
                                          Message = "a captured request record is not JSON" }

                                    None

                            match record with
                            | None -> ()
                            | Some parsedRecord ->
                                use record = parsedRecord

                                try
                                    match recordProblem line record.RootElement with
                                    | Some message ->
                                        findings.Add
                                            { Rule = "DEPRECATED.capture-record"
                                              Path = relativeName
                                              Line = lineNumber
                                              Message = message }
                                    | None ->
                                        match stringProperty record.RootElement "path" with
                                        | None ->
                                            findings.Add
                                                { Rule = "DEPRECATED.capture-record"
                                                  Path = relativeName
                                                  Line = lineNumber
                                                  Message = "a captured record has no string path, so it could not be checked" }
                                        | Some requestPath ->
                                            match wireOfRequestPath requestPath, stringProperty record.RootElement "method" with
                                            | None, _
                                            | Some "responses", Some ("GET" | "DELETE") -> ()
                                            | Some wire, _ ->
                                                match stringProperty record.RootElement "body" with
                                                | None ->
                                                    findings.Add
                                                        { Rule = "DEPRECATED.capture-body"
                                                          Path = relativeName
                                                          Line = lineNumber
                                                          Message =
                                                            sprintf
                                                                "a %s request was captured without a body, so it could not be checked"
                                                                wire }
                                                | Some body ->
                                                    try
                                                        use request = JsonDocument.Parse(body, documentOptions)

                                                        match structureProblem body request.RootElement with
                                                        | Some reason ->
                                                            findings.Add
                                                                { Rule = "DEPRECATED.capture-body"
                                                                  Path = relativeName
                                                                  Line = lineNumber
                                                                  Message =
                                                                    sprintf
                                                                        "a captured %s request body is not a valid JSON object: %s"
                                                                        wire
                                                                        reason }
                                                        | None ->
                                                            requests <- requests + 1

                                                            findings.AddRange(
                                                                documentFindings
                                                                    rules
                                                                    wire
                                                                    relativeName
                                                                    lineNumber
                                                                    request.RootElement
                                                            )
                                                    with _ ->
                                                        findings.Add
                                                            { Rule = "DEPRECATED.capture-body"
                                                              Path = relativeName
                                                              Line = lineNumber
                                                              Message =
                                                                sprintf
                                                                    "a captured %s request body is not JSON"
                                                                    wire }
                                with _ ->
                                    findings.Add
                                        { Rule = "DEPRECATED.capture-record"
                                          Path = relativeName
                                          Line = lineNumber
                                          Message = "a captured request record has a string that is not valid UTF-16" }

                totalRequests <- totalRequests + requests
                sourceResults.Add { Name = name; Files = files.Length; Requests = requests }

            if totalFiles = 0 then
                findings.Add(noFiles (MockCaptures.displayPath baseDirectory))

            if totalFiles > 0 && totalRequests = 0 && findings.Count = 0 then
                findings.Add
                    { Rule = "DEPRECATED.no-requests"
                      Path = MockCaptures.displayPath baseDirectory
                      Line = 0
                      Message = "scanned no generative upstream requests, so the guard proved nothing" }

            { Sources = List.ofSeq sourceResults
              Files = totalFiles
              Requests = totalRequests
              Findings = List.ofSeq findings }

    let private scanCapturesFrom rulesResult directory =
        let scoped = scanCaptureScopesFrom rulesResult directory [ ("captures", directory) ]
        { Files = scoped.Files
          Requests = scoped.Requests
          Findings = scoped.Findings }

    /// Captures mode over an explicit named set of directories, used by the gate so it scans only this
    /// run's `test` and `smoke` sources (never stale sibling files) and derives per-source coverage from
    /// the same scan.
    let scanCaptureScopes (baseDirectory: string) (sources: (string * string) list) : CaptureScopesScan =
        scanCaptureScopesFrom (readList ()) baseDirectory sources

    type CaptureRunVerdict =
        { Ok: bool
          Sources: (string * string) list
          Scan: CaptureScopesScan
          Coverage: CaptureCoverage }

    /// The gate's shared captures verdict for one run directory: builds this run's `test` and `smoke`
    /// sources, scans exactly them, and applies the per-source coverage threshold, so the gate and
    /// its self-tests share the source list and the final decision.
    let evaluateCaptureRun (captureRun: string) : CaptureRunVerdict =
        let sources =
            [ "test", MockCaptures.testDirectory captureRun
              "smoke", MockCaptures.smokeDirectory captureRun ]

        let scan = scanCaptureScopes captureRun sources
        let coverage = evaluateCaptureCoverage scan

        { Ok = scan.Findings.IsEmpty && coverage.Ok
          Sources = sources
          Scan = scan
          Coverage = coverage }

    /// Captures mode: the mock's JSONL request log, one record per line. A record on a generative path
    /// whose body is not JSON is a finding: the guard could not prove that request clean.
    let scanCaptures (directory: string) : CaptureScan =
        scanCapturesFrom (readList ()) directory

    /// Captures mode with an explicit deprecated-field list, so self-test can exercise list validation.
    let scanCapturesWith (listFile: string) (directory: string) : CaptureScan =
        scanCapturesFrom (readListFrom listFile) directory

    let summary (root: string) : string =
        sprintf "%d expected-upstream files" (fixtureFiles root |> List.length)

    /// Structured report for `deprecated-field-guard --json <path>`: the number of scanned files and every
    /// finding, in either fixture or captures mode.
    let writeJson (path: string) (scanned: int) (findings: DeprecatedFinding list) : unit =
        let fullPath = Path.GetFullPath path
        let directory = Path.GetDirectoryName fullPath

        if not (String.IsNullOrEmpty directory) then
            Directory.CreateDirectory directory |> ignore

        use stream = File.Create fullPath
        use writer = new Utf8JsonWriter(stream)
        writer.WriteStartObject()
        writer.WriteNumber("scanned", scanned)
        writer.WriteStartArray("findings")

        for finding in findings do
            writer.WriteStartObject()
            writer.WriteString("rule", finding.Rule)
            writer.WriteString("path", finding.Path)
            writer.WriteNumber("line", finding.Line)
            writer.WriteString("message", finding.Message)
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
