namespace Ghcp.Harness

/// `corpus-manifest`: imports a capture run's redacted tree into the committed corpus and writes the single
/// provenance file, `corpus-manifest.json`, from the run's own `capture-record.json`.
module CorpusManifest =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open CorpusJson

    type Settings =
        { CaptureRecord: string
          Install: string
          From: string
          RunId: int64
          CaptureDate: string
          Corpus: string }

    let private fail message =
        Console.Error.WriteLine("corpus-manifest: " + message)
        2

    let private parseSettings (arguments: string list) : Result<Settings, string> =
        let rec loop (values: Map<string, string>) (remaining: string list) : Result<Map<string, string>, string> =
            match remaining with
            | [] -> Ok values
            | name :: value :: tail when name.StartsWith("--", StringComparison.Ordinal) ->
                loop (Map.add name value values) tail
            | name :: [] when name.StartsWith("--", StringComparison.Ordinal) -> Error("missing value for " + name)
            | value :: _ -> Error("unexpected argument: " + value)

        match loop Map.empty arguments with
        | Error message -> Error message
        | Ok values ->
            let required name =
                match Map.tryFind name values with
                | Some value when not (String.IsNullOrWhiteSpace value) -> Some value
                | _ -> None

            match required "--capture-record", required "--install", required "--from", required "--run-id", required "--capture-date" with
            | Some record, Some install, Some from, Some runId, Some date ->
                match Int64.TryParse runId with
                | true, parsed when parsed > 0 ->
                    Ok
                        { CaptureRecord = Path.GetFullPath record
                          Install = Path.GetFullPath install
                          From = Path.GetFullPath from
                          RunId = parsed
                          CaptureDate = date
                          Corpus =
                            Path.GetFullPath(
                                defaultArg
                                    (Map.tryFind "--corpus" values)
                                    "tests/Ghcp.CodecTests/Fixtures/Corpus"
                            ) }
                | _ -> Error "--run-id must be a positive integer"
            | _ ->
                Error
                    "corpus-manifest requires --capture-record <file> --install <cli-install.json> --from <artifact dir> --run-id <n> --capture-date <yyyy-MM-dd>"
    let private text (node: Node) (segments: string list) =
        tryStringAt segments node |> Option.defaultValue ""

    let run (root: string) (arguments: string list) : int =
        match parseSettings arguments with
        | Error message -> fail message
        | Ok settings ->
            try
                let recordBytes = File.ReadAllBytes settings.CaptureRecord
                let record = parse recordBytes
                let install = parse (File.ReadAllBytes settings.Install)

                let cliPackage =
                    [ "name", text install [ "name" ]
                      "version", text install [ "version" ]
                      "integrity", text install [ "integrity" ] ]

                let outFiles =
                    match record with
                    | Object properties ->
                        match properties |> List.tryFind (fun (property, _) -> property = "outFiles") with
                        | Some(_, Array entries) ->
                            entries
                            |> List.choose (fun entry ->
                                match entry with
                                | Object members ->
                                    let field name =
                                        members |> List.tryFind (fun (property, _) -> property = name)
                                        |> Option.bind (fun (_, value) ->
                                            match value with
                                            | String item -> Some item
                                            | _ -> None)

                                    match field "path", field "sha256" with
                                    | Some path, Some digest -> Some(path, digest)
                                    | _ -> None
                                | _ -> None)
                        | _ -> []
                    | _ -> []

                let mutable copied = 0
                let mutable mismatched = 0

                for path, digest in outFiles do
                    if path.StartsWith("messages/claude-code/", StringComparison.Ordinal)
                       || path.StartsWith("count_tokens/claude-code/", StringComparison.Ordinal) then
                        let source = Path.Combine(settings.From, path.Replace('/', Path.DirectorySeparatorChar))
                        let destination = Path.Combine(settings.Corpus, path.Replace('/', Path.DirectorySeparatorChar))

                        if File.Exists source then
                            Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
                            File.Copy(source, destination, overwrite = true)

                            if sha256 (File.ReadAllBytes destination) <> digest then
                                mismatched <- mismatched + 1

                            copied <- copied + 1

                if mismatched > 0 then
                    fail (sprintf "%d imported file(s) do not match capture-record.json" mismatched)
                else
                    let corpus = settings.Corpus

                    let claudeCode =
                        if Directory.Exists(Path.Combine(corpus, "messages", "claude-code")) then
                            Directory.EnumerateFiles(Path.Combine(corpus, "messages", "claude-code"), "*.json")
                            |> Seq.filter (fun path ->
                                let name = Path.GetFileName path
                                not (
                                    name.EndsWith(".meta.json", StringComparison.Ordinal)
                                    || name.EndsWith(".oracle.json", StringComparison.Ordinal)
                                    || name.EndsWith(".out.chat.json", StringComparison.Ordinal)
                                ))
                            |> List.ofSeq
                        else
                            []

                    let countTokens =
                        if Directory.Exists(Path.Combine(corpus, "count_tokens", "claude-code")) then
                            Directory.EnumerateFiles(Path.Combine(corpus, "count_tokens", "claude-code"), "*.json")
                            |> Seq.filter (fun path ->
                                let name = Path.GetFileName path
                                not (
                                    name.Contains(".meta.", StringComparison.Ordinal)
                                    || name.Contains(".oracle.", StringComparison.Ordinal)
                                    || name.Contains(".out.", StringComparison.Ordinal)
                                ))
                            |> List.ofSeq
                        else
                            []

                    let ignoredRequests =
                        let path = Path.Combine(settings.From, "ignored.json")

                        if File.Exists path then
                            match parse (File.ReadAllBytes path) with
                            | Object properties ->
                                match properties |> List.tryFind (fun (property, _) -> property = "ignored") with
                                | Some(_, Array entries) ->
                                    entries
                                    |> List.choose (fun entry ->
                                        match entry with
                                        | Object members ->
                                            let field name =
                                                members |> List.tryFind (fun (property, _) -> property = name)
                                                |> Option.bind (fun (_, value) ->
                                                    match value with
                                                    | String item -> Some item
                                                    | _ -> None)

                                            match field "method", field "path" with
                                            | Some method, Some item ->
                                                // The manifest copies the run's counters; a constant would be a lie.
                                                let count =
                                                    members
                                                    |> List.tryFind (fun (property, _) -> property = "count")
                                                    |> Option.bind (fun (_, value) ->
                                                        match value with
                                                        | Number raw ->
                                                            match Int32.TryParse raw with
                                                            | true, parsed when parsed > 0 -> Some parsed
                                                            | _ -> None
                                                        | _ -> None)
                                                    |> Option.defaultValue 0

                                                Some(method, item, count)
                                            | _ -> None
                                        | _ -> None)
                                | _ -> []
                            | _ -> []
                        else
                            []



                    let proseEntries =
                        match record with
                        | Object properties ->
                            match properties |> List.tryFind (fun (property, _) -> property = "prose") with
                            | Some(_, Array entries) -> entries
                            | _ -> []
                        | _ -> []

                    let proseBlocks =
                        match record with
                        | Object properties ->
                            match properties |> List.tryFind (fun (property, _) -> property = "proseBlocksReplaced") with
                            | Some(_, Object members) ->
                                members
                                |> List.choose (fun (file, value) ->
                                    match value with
                                    | Number raw ->
                                        match Int32.TryParse raw with
                                        | true, count -> Some(file, count)
                                        | _ -> None
                                    | _ -> None)
                            | _ -> []
                        | _ -> []

                    let promptsPath = Path.Combine(corpus, "capture", "prompts.json")
                    let promptsDigest = sha256 (File.ReadAllBytes promptsPath)

                    let files =
                        claudeCode
                        |> List.append countTokens
                        |> List.map (fun path ->
                            Path.GetRelativePath(corpus, path).Replace('\\', '/'), sha256 (File.ReadAllBytes path))
                        |> List.sortWith (fun (left, _) (right, _) -> String.CompareOrdinal(left, right))

                    let target = Path.Combine(corpus, "corpus-manifest.json")
                    let buffer = new MemoryStream()

                    using (new Utf8JsonWriter(buffer, writerOptions)) (fun writer ->
                        writer.WriteStartObject()
                        writer.WriteNumber("schema", 1)
                        writer.WriteString("producer", text install [ "name" ] + "@" + text install [ "version" ])
                        writer.WriteStartObject("cliPackage")
                        for name, value in cliPackage do
                            writer.WriteString(name, value)
                        writer.WriteEndObject()
                        writer.WriteString("captureDate", settings.CaptureDate)
                        writer.WriteString("os", "linux")
                        writer.WriteString("rid", "linux-x64")

                        writer.WritePropertyName "enforcement"
                        writer.WriteRawValue(
                            match record with
                            | Object properties ->
                                match properties |> List.tryFind (fun (property, _) -> property = "enforcement") with
                                | Some(_, value) -> (encode value |> Encoding.UTF8.GetString)
                                | None -> "{}"
                            | _ -> "{}"
                        )

                        writer.WriteNumber("workflowRunId", settings.RunId)
                        writer.WriteString("promptsSha256", promptsDigest)
                        writer.WriteStartArray("redactionRules")

                        for rule in
                            [ "run-time-values"
                              "image-source-data"
                              "prose-leaves"
                              "client-injected-user-text"
                              "client-injected-tool-result" ] do
                            writer.WriteStringValue rule

                        writer.WriteEndArray()
                        writer.WriteStartArray("prose")
                        for entry in proseEntries do
                            writer.WriteRawValue(encode entry |> Encoding.UTF8.GetString)
                        writer.WriteEndArray()
                        writer.WriteStartObject("proseBlocksReplaced")
                        for file, count in proseBlocks do
                            writer.WriteNumber(file, count)
                        writer.WriteEndObject()
                        writer.WriteStartArray("ignoredRequests")
                        for method, path, count in ignoredRequests do
                            writer.WriteStartObject()
                            writer.WriteString("method", method)
                            writer.WriteString("path", path)
                            writer.WriteNumber("count", count)
                            writer.WriteEndObject()
                        writer.WriteEndArray()
                        writer.WriteStartObject("counts")
                        writer.WriteNumber("messages/claude-code", List.length claudeCode)
                        writer.WriteNumber("count_tokens/claude-code", List.length countTokens)
                        writer.WriteEndObject()
                        writer.WriteStartArray("files")
                        for path, digest in files do
                            writer.WriteStartObject()
                            writer.WriteString("path", path)
                            writer.WriteString("sha256", digest)
                            writer.WriteEndObject()
                        writer.WriteEndArray()
                        writer.WriteBoolean(
                            "scratchDeleted",
                            match record with
                            | Object properties ->
                                properties
                                |> List.exists (fun (property, value) ->
                                    property = "scratchDeleted"
                                    && (match value with
                                        | Bool flag -> flag
                                        | _ -> false))
                            | _ -> false
                        )
                        writer.WriteEndObject()
                        writer.Flush())

                    File.WriteAllBytes(target, buffer.ToArray())
                    printfn "corpus-manifest: imported %d file(s), %d recorded bodies, %d prose entries -> %s" copied (List.length claudeCode) (List.length proseEntries) (Path.GetRelativePath(root, target))
                    0
            with ex ->
                fail ex.Message
