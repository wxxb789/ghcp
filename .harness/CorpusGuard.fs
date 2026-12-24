namespace Ghcp.Harness

/// `corpus-guard`: the entry point. It parses every file with System.Text.Json, never with a regex,
/// and it shares the redactor's classifier and tokenizer so the guard and the driver cannot drift. The
/// checks live in `CorpusGuard.Manifest.fs`, `CorpusGuard.Prose.fs` and `CorpusGuard.Content.fs`.
module CorpusGuard =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.Net
    open System.Net.Mail
    open System.Text
    open System.Text.Json
    open CorpusJson
    open CorpusRedaction
    open CorpusGuardModel

    // -------------------------------------------------------------- inspect

    let inspect (root: string) : Report =
        let corpus = corpusDirectory root
        let findings = ResizeArray<Finding>()

        if not (Directory.Exists corpus) then
            findings.Add(finding "corpus-guard.minimum" "tests/Ghcp.CodecTests/Fixtures/Corpus" "" "the corpus directory is missing")
            findings.Add(finding "corpus-guard.manifest" "corpus-manifest.json" "" "the manifest is missing")
            { RealUnique = 0; AllUnique = 0; Files = 0; Findings = List.ofSeq findings }
        else
            let recorded = requestFiles (Path.Combine(corpus, "messages", "claude-code"))
            let synthetic = requestFiles (Path.Combine(corpus, "messages", "synthetic"))
            let manifestPath = Path.Combine(corpus, "corpus-manifest.json")
            let claudeCodeDirectory = Path.Combine(corpus, "messages", "claude-code")

            if not (File.Exists manifestPath) then
                findings.Add(finding "corpus-guard.manifest" "corpus-manifest.json" "" "the manifest is missing")

            if not (Directory.Exists claudeCodeDirectory) then
                findings.Add(finding "corpus-guard.minimum" "messages/claude-code" "" "no recorded requests are committed")

            let prose =
                if File.Exists manifestPath then
                    use document = JsonDocument.Parse(File.ReadAllBytes manifestPath)
                    let manifest = parseElement document.RootElement

                    match manifest with
                    | Object properties ->
                        match properties |> List.tryFind (fun (property, _) -> property.Raw = "prose") with
                        | Some(_, Array entries) ->
                            entries
                            |> List.choose (fun entry ->
                                match entry with
                                | Object members ->
                                    let field name =
                                        members |> List.tryFind (fun (property, _) -> property.Raw = name)
                                        |> Option.bind (fun (_, value) ->
                                            match value with
                                            | String text -> Some text.Raw
                                            | _ -> None)

                                    let originalBytes =
                                        members |> List.tryFind (fun (property, _) -> property.Raw = "originalBytes")
                                        |> Option.bind (fun (_, value) ->
                                            match value with
                                            | Number raw ->
                                                match Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture) with
                                                | true, parsed -> Some parsed
                                                | _ -> None
                                            | _ -> None)

                                    match field "file", field "pointer", field "originalSha256" with
                                    | Some file, Some pointer, Some digest ->
                                        Some
                                            { File = file
                                              Pointer = pointer
                                              OriginalSha256 = digest
                                              OriginalBytes = defaultArg originalBytes 0 }
                                    | _ -> None
                                | _ -> None)
                        | _ -> []
                    | _ -> []
                else
                    []

            let vocabulary =
                let path = Path.Combine(corpus, "capture", "scratch-vocabulary.json")

                if File.Exists path then
                    use document = JsonDocument.Parse(File.ReadAllBytes path)

                    match parseElement document.RootElement with
                    | Object properties ->
                        match properties |> List.tryFind (fun (property, _) -> property.Raw = "words") with
                        | Some(_, Array words) ->
                            words
                            |> List.choose (fun word ->
                                match word with
                                | String value -> Some value.Text
                                | _ -> None)
                            |> Set.ofList
                        | _ -> Set.empty
                    | _ -> Set.empty
                else
                    Set.empty

            let prompts =
                let path = Path.Combine(corpus, "capture", "prompts.json")

                if File.Exists path then
                    use document = JsonDocument.Parse(File.ReadAllBytes path)
                    document.RootElement.GetProperty("prompts").EnumerateArray()
                    |> Seq.map (fun entry -> entry.GetProperty("text").GetString() |> Option.ofObj |> Option.defaultValue "")
                    |> List.ofSeq
                else
                    []

            let png =
                let path = Path.Combine(corpus, "capture", "scratch-vocabulary.json")

                if File.Exists path then
                    use document = JsonDocument.Parse(File.ReadAllBytes path)

                    match parseElement document.RootElement with
                    | Object properties ->
                        match properties |> List.tryFind (fun (property, _) -> property.Raw = "image") with
                        | Some(_, inner) ->
                            (match tryStringAt [ "base64" ] inner with
                             | Some value -> value.Raw
                             | None -> "")
                        | _ -> ""
                    | _ -> ""
                else
                    ""

            let rules =
                { Substitutions = []
                  Vocabulary = vocabulary
                  Prompts = prompts
                  PngBase64 = png }

            if File.Exists manifestPath then
                use document = JsonDocument.Parse(File.ReadAllBytes manifestPath)
                findings.AddRange(CorpusGuardManifest.findings corpus (parseElement document.RootElement))

            // Prose applies to recorded request bodies: an oracle or expected-body sidecar repeats the filler but
            // is derived from the same entries, so scanning it would double-count.
            findings.AddRange(
                CorpusGuardProse.findings
                    corpus
                    rules
                    prose
                    (requestFiles (Path.Combine(corpus, "messages", "claude-code")) |> List.map (relative corpus))
            )
            findings.AddRange(CorpusGuardContent.findings corpus)

            let realUnique = distinctDigests recorded

            let allUnique =
                distinctDigests (recorded @ synthetic)

            if realUnique < 40 then
                findings.Add(
                    finding
                        "corpus-guard.minimum"
                        "messages/claude-code"
                        ""
                        (sprintf "realUnique is %d; at least 40 distinct recorded bodies are required" realUnique)
                )

            if allUnique < 50 then
                findings.Add(
                    finding
                        "corpus-guard.minimum"
                        "messages"
                        ""
                        (sprintf "allUnique is %d; at least 50 distinct bodies are required" allUnique)
                )

            { RealUnique = realUnique
              AllUnique = allUnique
              Files = allCorpusFiles corpus |> List.length
              Findings = List.ofSeq findings }

    let summary (report: Report) =
        sprintf "realUnique %d, allUnique %d, %d files" report.RealUnique report.AllUnique report.Files

    let formatJson (report: Report) : string =
        let buffer = new MemoryStream()

        using (new Utf8JsonWriter(buffer)) (fun writer ->
            writer.WriteStartObject()
            writer.WriteNumber("schema", 1)
            writer.WriteNumber("realUnique", report.RealUnique)
            writer.WriteNumber("allUnique", report.AllUnique)
            writer.WriteNumber("files", report.Files)
            writer.WriteStartArray("findings")

            for item in report.Findings do
                writer.WriteStartObject()
                writer.WriteString("rule", item.Rule)
                writer.WriteString("path", item.Path)
                writer.WriteString("pointer", item.Pointer)
                writer.WriteString("message", item.Message)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteEndObject()
            writer.Flush())

        Encoding.UTF8.GetString(buffer.ToArray())

    let writeJson (path: string) (report: Report) : unit =
        let directory = Path.GetDirectoryName path

        if not (String.IsNullOrEmpty directory) then
            Directory.CreateDirectory directory |> ignore

        File.WriteAllText(path, formatJson report, UTF8Encoding(false))

    let format (item: Finding) = sprintf "%s %s%s %s" item.Rule item.Path item.Pointer item.Message
