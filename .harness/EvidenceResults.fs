namespace Ghcp.Harness

module EvidenceResults =

    open System
    open System.IO
    open System.Security.Cryptography
    open System.Text
    open System.Text.Json

    type EvidenceFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    let finding rule path line message : EvidenceFinding =
        { Rule = rule; Path = path; Line = line; Message = message }

    let private pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
        else StringComparer.Ordinal

    let normalizeFull (path: string) : string =
        Path.TrimEndingDirectorySeparator(Path.GetFullPath path)

    let samePath (left: string) (right: string) : bool =
        pathComparer.Equals(normalizeFull left, normalizeFull right)

    let within (root: string) (path: string) : bool =
        let root = normalizeFull root
        let path = normalizeFull path

        let rec climb (current: string) =
            if String.IsNullOrEmpty current then false
            elif pathComparer.Equals(current, root) then true
            else
                let parent = Path.GetDirectoryName current

                if String.IsNullOrEmpty parent || pathComparer.Equals(parent, current) then false
                else climb parent

        climb path

    let hasParentSegment (path: string) : bool =
        let rec check (current: string) =
            if String.IsNullOrEmpty current then false
            else
                let name = Path.GetFileName current

                if String.Equals(name, "..", StringComparison.Ordinal) then true
                else
                    let parent = Path.GetDirectoryName current

                    if String.IsNullOrEmpty parent || String.Equals(parent, current, StringComparison.Ordinal) then false
                    else check parent

        check path

    let mutationPathAllowed (root: string) (relativePath: string) : bool =
        if String.IsNullOrEmpty relativePath || Path.IsPathRooted relativePath || hasParentSegment relativePath then
            false
        else
            let full = Path.GetFullPath(relativePath, root)

            [ "src"; "tools"; "tests"; ".harness"; "bench"; "ui" ]
            |> List.exists (fun segment -> within (Path.Combine(root, segment)) full)

    let sha256Hex (bytes: byte[]) : string =
        SHA256.HashData bytes |> Convert.ToHexString

    // ---- Markdown model parsed by the analyzer child (Markdig) ----
    type MdLink =
        { Line: int
          Url: string
          Image: bool
          Definition: bool
          Column: int
          RowLine: int }

    type MdCell =
        { Text: string
          Links: string list
          Codes: string list }

    type MdRow =
        { Line: int
          StatusWord: string
          Cells: MdCell list }

    type MdTable =
        { Line: int
          Section: string
          SectionLevel: int
          SectionLine: int
          HeaderLine: int
          Header: string list
          Rows: MdRow list }

    type MdHeading =
        { Level: int
          Text: string
          Line: int }

    type MdParagraph =
        { Text: string
          Line: int }

    type MdFile =
        { Path: string
          Headings: MdHeading list
          Paragraphs: MdParagraph list
          Tables: MdTable list
          Links: MdLink list
          StatusWord: string }

    let private jsonString (element: JsonElement) (name: string) : string =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.String ->
            match value.GetString() with
            | null -> ""
            | text -> text
        | _ -> ""

    let private jsonInt (element: JsonElement) (name: string) : int =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.Number ->
            match value.TryGetInt32() with
            | true, parsed -> parsed
            | _ -> 0
        | _ -> 0

    let private jsonBool (element: JsonElement) (name: string) : bool =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.True -> true
        | _ -> false

    let private jsonStrings (element: JsonElement) (name: string) : string list =
        match element.TryGetProperty name with
        | true, array when array.ValueKind = JsonValueKind.Array ->
            [ for item in array.EnumerateArray() do
                  if item.ValueKind = JsonValueKind.String then
                      match item.GetString() with
                      | null -> ()
                      | text -> yield text ]
        | _ -> []

    let private parseMdFile (element: JsonElement) : MdFile =
        let headings =
            match element.TryGetProperty "headings" with
            | true, array when array.ValueKind = JsonValueKind.Array ->
                [ for item in array.EnumerateArray() ->
                      { Level = jsonInt item "level"
                        Text = jsonString item "text"
                        Line = jsonInt item "line" } ]
            | _ -> []

        let paragraphs =
            match element.TryGetProperty "paragraphs" with
            | true, array when array.ValueKind = JsonValueKind.Array ->
                [ for item in array.EnumerateArray() ->
                      { Text = jsonString item "text"
                        Line = jsonInt item "line" } ]
            | _ -> []

        let tables =
            match element.TryGetProperty "tables" with
            | true, array when array.ValueKind = JsonValueKind.Array ->
                [ for item in array.EnumerateArray() ->
                      let rows =
                          match item.TryGetProperty "rows" with
                          | true, rowArray when rowArray.ValueKind = JsonValueKind.Array ->
                              [ for row in rowArray.EnumerateArray() ->
                                    let cells =
                                        match row.TryGetProperty "cells" with
                                        | true, cellArray when cellArray.ValueKind = JsonValueKind.Array ->
                                            [ for cell in cellArray.EnumerateArray() ->
                                                  { Text = jsonString cell "text"
                                                    Links = jsonStrings cell "links"
                                                    Codes = jsonStrings cell "codes" } ]
                                        | _ -> []

                                    { Line = jsonInt row "line"
                                      StatusWord = jsonString row "statusWord"
                                      Cells = cells } ]
                          | _ -> []

                      { Line = jsonInt item "line"
                        Section = jsonString item "section"
                        SectionLevel = jsonInt item "sectionLevel"
                        SectionLine = jsonInt item "sectionLine"
                        HeaderLine = jsonInt item "headerLine"
                        Header = jsonStrings item "header"
                        Rows = rows } ]
            | _ -> []

        let links =
            match element.TryGetProperty "links" with
            | true, array when array.ValueKind = JsonValueKind.Array ->
                [ for item in array.EnumerateArray() ->
                      { Line = jsonInt item "line"
                        Url = jsonString item "url"
                        Image = jsonBool item "image"
                        Definition = jsonBool item "definition"
                        Column = jsonInt item "column"
                        RowLine = jsonInt item "rowLine" } ]
            | _ -> []

        { Path = jsonString element "path"
          Headings = headings
          Paragraphs = paragraphs
          Tables = tables
          Links = links
          StatusWord = jsonString element "statusWord" }

    /// Parses Markdown files relative to `root` through the analyzer child that owns Markdig.
    let readMarkdown
        (root: string)
        (relativePaths: string list)
        : Result<Map<string, MdFile>, string> =
        if relativePaths.IsEmpty then
            Ok Map.empty
        else
            let pairs =
                [ for relative in relativePaths ->
                      let full = Path.GetFullPath(Path.Combine(root, relative))
                      relative, full ]

            match AnalyzerHost.parseMarkdown root (pairs |> List.map snd) with
            | Error message -> Error message
            | Ok json ->
                try
                    use document = JsonDocument.Parse json
                    let rootElement = document.RootElement

                    if jsonInt rootElement "schema" <> 1 then Error "unsupported Markdown parse schema"
                    else
                        let byPath =
                            pairs
                            |> List.map (fun (relative, full) -> normalizeFull full, relative)
                            |> Map.ofList

                        let files =
                            match rootElement.TryGetProperty "files" with
                            | true, array when array.ValueKind = JsonValueKind.Array ->
                                [ for item in array.EnumerateArray() ->
                                      let path = jsonString item "path"
                                      let parsed = parseMdFile item

                                      let relative =
                                          match byPath.TryFind(normalizeFull path) with
                                          | Some value -> value
                                          | None -> path

                                      path, { parsed with Path = relative } ]
                            | _ -> []

                        let missing =
                            pairs
                            |> List.filter (fun (_, full) ->
                                files |> List.exists (fun (path, _) -> samePath path full) |> not)
                            |> List.map fst

                        if not missing.IsEmpty then
                            Error("analyzer Markdown parse omitted: " + String.Join(", ", missing))
                        else
                            Ok(files |> List.map (fun (_, file) -> file.Path, file) |> Map.ofList)
                with ex -> Error(sprintf "Markdown parse JSON failed: %s" ex.Message)

    // ---- Mutation descriptors (schema 2) ----
    type MutationSpec =
        { Path: string
          Line: int
          Old: string
          New: string }

    type RestoredSpec =
        { Path: string
          Line: int }

    type MutationDescriptor =
        { Commit: string
          Command: string
          Mutation: MutationSpec
          Restored: RestoredSpec }

    let private requiredString (root: JsonElement) (name: string) : Result<string, string> =
        match root.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.String ->
            match value.GetString() with
            | null -> Error(sprintf "%s must be a string" name)
            | text -> Ok text
        | _ -> Error(sprintf "%s must be a string" name)

    let private requiredInt (root: JsonElement) (name: string) : Result<int, string> =
        match root.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.Number ->
            match value.TryGetInt32() with
            | true, parsed when parsed > 0 -> Ok parsed
            | _ -> Error(sprintf "%s must be a positive integer" name)
        | _ -> Error(sprintf "%s must be a positive integer" name)

    let private requiredObject (root: JsonElement) (name: string) : Result<JsonElement, string> =
        match root.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.Object -> Ok value
        | _ -> Error(sprintf "%s must be an object" name)

    let isHexSha (value: string) : bool =
        if value.Length <> 40 then false
        else
            try
                Convert.FromHexString value |> ignore
                true
            with _ -> false

    let readDescriptor (path: string) : Result<MutationDescriptor, string> =
        if not (File.Exists path) then
            Error(sprintf "mutation descriptor is missing: %s" path)
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)
                let root = document.RootElement

                if root.ValueKind <> JsonValueKind.Object then Error "descriptor must be a JSON object"
                elif not (root.TryGetProperty "schema" |> fst) || (jsonInt root "schema" <> 2) then
                    Error "descriptor schema must be 2"
                else
                    let bind result action =
                        match result with
                        | Ok value -> action value
                        | Error message -> Error message

                    bind (requiredString root "commit") (fun commit ->
                        if not (isHexSha commit) then Error "commit must be a 40-hex SHA"
                        else
                            bind (requiredString root "command") (fun command ->
                                if String.IsNullOrWhiteSpace command then Error "command must be nonempty"
                                else
                                    bind (requiredObject root "mutation") (fun mutation ->
                                        bind (requiredString mutation "path") (fun mutationPath ->
                                            bind (requiredInt mutation "line") (fun mutationLine ->
                                                bind (requiredString mutation "old") (fun oldLine ->
                                                    bind (requiredString mutation "new") (fun newLine ->
                                                        bind (requiredObject root "restored") (fun restored ->
                                                            bind (requiredString restored "path") (fun restoredPath ->
                                                                bind (requiredInt restored "line") (fun restoredLine ->
                                                                    Ok
                                                                        { Commit = commit
                                                                          Command = command
                                                                          Mutation =
                                                                            { Path = mutationPath
                                                                              Line = mutationLine
                                                                              Old = oldLine
                                                                              New = newLine }
                                                                          Restored =
                                                                            { Path = restoredPath
                                                                              Line = restoredLine } }))))))))))
            with ex -> Error(sprintf "descriptor JSON failed: %s" ex.Message)

    // ---- Harness self-test JSON logs ----
    type HarnessCase =
        { Name: string
          Passed: bool
          NotRun: bool
          Rule: string
          Rules: string list
          Detail: string }

    let private boolProperty (root: JsonElement) (name: string) (missing: Result<bool, string>) : Result<bool, string> =
        match root.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.True -> Ok true
        | true, value when value.ValueKind = JsonValueKind.False -> Ok false
        | true, _ -> Error(sprintf "%s must be a boolean" name)
        | _ -> missing

    /// `name` and `passed` are required and `notRun` defaults to false, as `CaseResults.verifySelfTests` reads
    /// `self-test --json`; a case without them, or two cases with one name, cannot prove which case ran how.
    let readHarnessLog (path: string) : Result<HarnessCase list, string> =
        try
            use document = JsonDocument.Parse(File.ReadAllText path)
            let root = document.RootElement

            if root.ValueKind <> JsonValueKind.Object then Error "self-test log must be a JSON object"
            elif jsonInt root "schema" <> 1 then Error "self-test log schema must be 1"
            else
                match root.TryGetProperty "cases" with
                | true, cases when cases.ValueKind = JsonValueKind.Array ->
                    let parsed =
                        [ for item in cases.EnumerateArray() ->
                              let passed = boolProperty item "passed" (Error "passed must be a boolean")

                              match requiredString item "name", passed, boolProperty item "notRun" (Ok false) with
                              | Ok name, Ok passed, Ok notRun when name <> "" ->
                                  Ok
                                      { Name = name
                                        Passed = passed
                                        NotRun = notRun
                                        Rule = jsonString item "rule"
                                        Rules = jsonStrings item "rules"
                                        Detail = jsonString item "detail" }
                              | Error message, _, _
                              | _, Error message, _
                              | _, _, Error message -> Error(sprintf "self-test case %s" message)
                              | _ -> Error "self-test case name must be nonempty" ]

                    match parsed |> List.tryPick (function Error message -> Some message | Ok _ -> None) with
                    | Some message -> Error message
                    | None ->
                        let valid = parsed |> List.choose (function Ok item -> Some item | Error _ -> None)

                        if valid.IsEmpty then Error "self-test log has no cases"
                        elif (valid |> List.distinctBy (fun item -> item.Name) |> List.length) <> valid.Length then
                            Error "self-test log has duplicate case names"
                        else Ok valid
                | _ -> Error "self-test log is missing the cases array"
        with ex -> Error(sprintf "self-test log JSON failed: %s" ex.Message)

    /// A not-run case is neither a failure nor a pass.
    let harnessFailed (item: HarnessCase) : bool = not item.Passed && not item.NotRun

    let harnessPassed (item: HarnessCase) : bool = item.Passed && not item.NotRun

    let harnessSignature (cases: HarnessCase list) : string =
        cases
        |> List.map (fun item -> item.Name, item.Passed, item.NotRun, item.Rule, String.Join(",", item.Rules), item.Detail)
        |> List.sortWith compare
        |> List.map (fun (name, passed, notRun, rule, rules, detail) ->
            String.Join("\u001f", [| name; string passed; string notRun; rule; rules; detail |]))
        |> fun parts -> String.Join("\u001e", parts)

    // ---- v1 freeze manifest ----
    let manifestPath = "docs/evidence/v1-manifest.json"

    let readManifest (path: string) : Result<Map<string, string>, string> =
        try
            use document = JsonDocument.Parse(File.ReadAllText path)
            let root = document.RootElement

            if jsonInt root "schema" <> 1 then Error "manifest schema must be 1"
            else
                match root.TryGetProperty "files" with
                | true, files when files.ValueKind = JsonValueKind.Object ->
                    Ok
                        (files.EnumerateObject()
                         |> Seq.map (fun property ->
                             let value =
                                 if property.Value.ValueKind = JsonValueKind.String then
                                     property.Value.GetString()
                                 else
                                     ""
                             property.Name, value)
                         |> Map.ofSeq)
                | _ -> Error "manifest is missing the files object"
        with ex -> Error(sprintf "manifest JSON failed: %s" ex.Message)

    let isV1LogPath (path: string) : bool =
        let extension = Path.GetExtension path
        let stemExtension = Path.GetExtension(Path.GetFileNameWithoutExtension path)
        String.Equals(extension, ".txt", StringComparison.Ordinal)
        && (String.Equals(stemExtension, ".red", StringComparison.Ordinal)
            || String.Equals(stemExtension, ".green", StringComparison.Ordinal))

    let fileSha256 (path: string) : string option =
        try
            match File.ReadAllBytes path |> sha256Hex with
            | null -> None
            | value -> Some value
        with _ -> None

