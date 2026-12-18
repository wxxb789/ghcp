namespace Ghcp.Harness

/// Decision 15 (canonical-ir.md section 4). `.harness/deprecated-fields.json` lists, per upstream wire,
/// every field the current official reference marks deprecated together with its action. A listed field
/// never reaches the wire, so the guard scans the checked-in expected-upstream fixtures (default mode)
/// and the mock JSONL captures (`--captures <dir>`) and reports any occurrence. Zero scanned files is a
/// finding: a guard that scanned nothing proved nothing.
module DeprecatedFieldGuard =

    open System
    open System.IO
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
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
        | _ -> None

    let private readListFrom (path: string) : Result<DeprecatedRule list, DeprecatedFinding> =
        if not (File.Exists path) then
            Error
                { Rule = "DEPRECATED.list-missing"
                  Path = ListFile
                  Line = 0
                  Message = "the per-wire deprecated-field list is missing, so no field was checked" }
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)
                let rules = ResizeArray<DeprecatedRule>()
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
                                    rules.Add
                                        { Id = id
                                          Wire = wire
                                          Path = entryPath
                                          Value = stringProperty entry "value"
                                          Action = action
                                          Mapping = Option.defaultValue "" (stringProperty entry "mapping") }
                                | _ -> report (sprintf "a %s entry has no id, path or action" wire)
                        | _ -> report (sprintf "wires.%s is missing or is not an array" wire)
                | _ -> report "wires is missing or is not an object"

                match problem with
                | Some message -> Error(invalid message)
                | None when rules.Count = 0 -> Error(invalid "the list has no entries, so no field was checked")
                | None -> Ok(List.ofSeq rules)
            with ex ->
                Error(invalid ex.Message)

    let private readList () : Result<DeprecatedRule list, DeprecatedFinding> =
        readListFrom (listPath ())

    /// Splits a rule path into property names and `*` array wildcards: `a[*].b` becomes `["a"; "*"; "b"]`.
    let rec private expandSegment (segment: string) : string list =
        if segment.EndsWith("[*]", StringComparison.Ordinal) then
            let head = segment.Substring(0, segment.Length - 3)
            let prefix = if head.Length = 0 then [] else expandSegment head
            prefix @ [ "*" ]
        elif segment.Length = 0 then
            []
        else
            [ segment ]

    let private pathSegments (path: string) : string list =
        path.Split('.') |> Seq.collect expandSegment |> List.ofSeq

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
        (rules: DeprecatedRule list)
        (wire: string)
        (relativePath: string)
        (root: JsonElement)
        : DeprecatedFinding list =
        rules
        |> List.filter (fun rule -> rule.Wire = wire)
        |> List.collect (fun rule ->
            walk root (pathSegments rule.Path) ""
            |> List.filter (fun (_, value) ->
                match rule.Value with
                | None -> true
                | Some expected -> value.ValueKind = JsonValueKind.String && value.GetString() = expected)
            |> List.map (fun (jsonPath, _) ->
                { Rule = "DEPRECATED.listed-field"
                  Path = relativePath
                  Line = 0
                  Message = describe rule jsonPath }))

    /// A fixture case name declares its upstream wire: `<case>.out.<wire>.json` or `upstream.<wire>.json`.
    /// Oracle files never declare the wire the proxy sends, so they are never scanned.
    let private wireOfName (name: string) : string option =
        if name.Contains(".oracle.", StringComparison.Ordinal) then
            None
        else
            wires
            |> List.tryFind (fun wire ->
                name.EndsWith(".out." + wire + ".json", StringComparison.Ordinal)
                || name = "upstream." + wire + ".json")

    /// Fixture mode scope: the checked-in expected-upstream files, as `(wire, repository relative path)`.
    let fixtureFiles (root: string) : (string * string) list =
        let buildOutput =
            [ "bin"; "obj"; "artifacts"; "TestResults"; "node_modules" ] |> Set.ofList

        let filesUnder (area: string) : string list =
            let directory = Path.Combine(root, area.Replace('/', Path.DirectorySeparatorChar))

            if Directory.Exists directory then
                Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                |> Seq.map (fun path -> Path.GetRelativePath(root, path).Replace('\\', '/'))
                |> Seq.filter (fun relative ->
                    not (relative.Split('/') |> Array.exists buildOutput.Contains))
                |> List.ofSeq
            else
                []

        [ yield! filesUnder "tests"
                 |> List.filter (fun relative -> relative.Contains("/Fixtures/", StringComparison.Ordinal))
          yield! filesUnder "bench/scenarios" ]
        |> List.choose (fun relative ->
            match wireOfName (Path.GetFileName relative) with
            | Some wire -> Some(wire, relative)
            | None -> None)
        |> List.sortBy snd

    let private fileFindings (rules: DeprecatedRule list) (wire: string) (root: string) (relativePath: string) =
        try
            use document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, relativePath)))

            documentFindings rules wire relativePath document.RootElement
        with ex ->
            [ { Rule = "DEPRECATED.file-invalid"
                Path = relativePath
                Line = 0
                Message = "expected-upstream file is not a JSON document: " + ex.Message } ]

    let private noFiles (scope: string) : DeprecatedFinding =
        { Rule = "DEPRECATED.no-files"
          Path = scope
          Line = 0
          Message = "scanned no files, so the guard proved nothing" }

    /// Default mode: every checked-in expected-upstream fixture.
    let scan (root: string) : DeprecatedFinding list =
        match readList () with
        | Error finding -> [ finding ]
        | Ok rules ->
            let files = fixtureFiles root

            if files.IsEmpty then
                [ noFiles "tests/**/Fixtures/**/*.out.<wire>.json; bench/scenarios/**/upstream.<wire>.json" ]
            else
                files |> List.collect (fun (wire, relative) -> fileFindings rules wire root relative)

    /// The wire a captured upstream request went to, from its path; None for every non-generative endpoint.
    let private wireOfRequestPath (path: string) : string option =
        let query = path.IndexOf('?')
        let clean = if query >= 0 then path.Substring(0, query) else path

        if clean.EndsWith("/chat/completions", StringComparison.Ordinal) then
            Some "chat"
        elif clean.EndsWith("/responses", StringComparison.Ordinal) then
            Some "responses"
        elif clean.EndsWith("/v1/messages", StringComparison.Ordinal) || clean.EndsWith("/messages", StringComparison.Ordinal) then
            Some "messages"
        else
            None

    let private scanCapturesFrom
        (rulesResult: Result<DeprecatedRule list, DeprecatedFinding>)
        (directory: string)
        : CaptureScan =
        match rulesResult with
        | Error finding -> { Files = 0; Requests = 0; Findings = [ finding ] }
        | Ok rules ->
            let files =
                if Directory.Exists directory then
                    Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.AllDirectories)
                    |> Seq.sort
                    |> List.ofSeq
                else
                    []

            let findings = ResizeArray<DeprecatedFinding>()
            let mutable requests = 0

            if files.IsEmpty then
                findings.Add(noFiles (directory.Replace('\\', '/')))

            for file in files do
                let name = Path.GetFileName file

                let lines = File.ReadAllLines file

                for index = 0 to lines.Length - 1 do
                    let line = lines.[index]
                    let lineNumber = index + 1

                    if not (String.IsNullOrWhiteSpace line) then
                        let record =
                            try
                                Some(JsonDocument.Parse line)
                            with ex ->
                                findings.Add
                                    { Rule = "DEPRECATED.capture-record"
                                      Path = name
                                      Line = lineNumber
                                      Message = sprintf "a captured request record is not JSON: %s" ex.Message }

                                None

                        match record with
                        | None -> ()
                        | Some parsedRecord ->
                            use record = parsedRecord
                            let requestPath = stringProperty record.RootElement "path"

                            match requestPath |> Option.bind wireOfRequestPath with
                            | None -> ()
                            | Some wire ->
                                requests <- requests + 1

                                match stringProperty record.RootElement "body" with
                                | None ->
                                    findings.Add
                                        { Rule = "DEPRECATED.capture-body"
                                          Path = name
                                          Line = lineNumber
                                          Message = sprintf "a %s request was captured without a body, so it could not be checked" wire }
                                | Some body ->
                                    try
                                        use request = JsonDocument.Parse body
                                        findings.AddRange(documentFindings rules wire name request.RootElement)
                                    with ex ->
                                        findings.Add
                                            { Rule = "DEPRECATED.capture-body"
                                              Path = name
                                              Line = lineNumber
                                              Message = sprintf "a captured %s request body is not JSON: %s" wire ex.Message }

            { Files = files.Length
              Requests = requests
              Findings = List.ofSeq findings }

    /// Captures mode: the mock's JSONL request log, one record per line. A record on a generative path
    /// whose body is not JSON is a finding: the guard could not prove that request clean.
    let scanCaptures (directory: string) : CaptureScan =
        scanCapturesFrom (readList ()) directory

    /// Captures mode with an explicit deprecated-field list, so self-test can exercise list validation.
    let scanCapturesWith (listFile: string) (directory: string) : CaptureScan =
        scanCapturesFrom (readListFrom listFile) directory

    let summary (root: string) : string =
        sprintf "%d expected-upstream files" (fixtureFiles root |> List.length)
