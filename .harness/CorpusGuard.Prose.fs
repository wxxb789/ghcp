namespace Ghcp.Harness

/// `corpus-guard` check 2: prose leaves, filler lengths and the token rule.
module CorpusGuardProse =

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

    // ---------------------------------------------------------------- prose

    let leafStrings (path: string) : string list =
        if not (File.Exists path) then
            []
        else
            let text = File.ReadAllText path

            try
                strings [] (parse (Encoding.UTF8.GetBytes text)) |> List.map (fun (_, leaf) -> leaf.Raw)
            with _ ->
                []

    /// Every committed text a string leaf may equal verbatim: prompts, the response script, the vocabulary.
    let promptsAndScript (corpus: string) : Set<string> =
        let promptTexts =
            let path = Path.Combine(corpus, "capture", "prompts.json")

            if File.Exists path then
                use document = JsonDocument.Parse(File.ReadAllBytes path)
                document.RootElement.GetProperty("prompts").EnumerateArray()
                |> Seq.map (fun entry -> entry.GetProperty("text").GetString() |> Option.ofObj |> Option.defaultValue "")
                |> List.ofSeq
            else
                []

        promptTexts
        @ leafStrings (Path.Combine(corpus, "capture", "response-script.json"))
        @ leafStrings (Path.Combine(corpus, "capture", "scratch-vocabulary.json"))
        |> Set.ofList

    let findings (corpus: string) (rules: Rules) (prose: ProseEntry list) (paths: string list) : Finding list =
        let findings = ResizeArray<Finding>()
        let allowed = promptsAndScript corpus

        for path in paths do
            let node =
                try
                    Some(parse (File.ReadAllBytes(Path.Combine(corpus, path))))
                with _ ->
                    None

            match node with
            | None -> ()
            | Some root ->
                let classification = classify root

                let entryFor (pointer: string) =
                    prose |> List.tryFind (fun entry -> entry.File = path && entry.Pointer = pointer)

                let committed = strings [] root
                let committedPointers = committed |> List.map (fun (segments, _) -> pointer segments) |> Set.ofList

                for segments, value in committed do
                    let pointer = pointer segments
                    let entry = entryFor pointer

                    let fillerEntry = if isFiller value.Raw then entry else None

                    let requireFillerEntry (rule: string) (message: string) =
                        match entry with
                        | None -> findings.Add(finding "corpus-guard.prose-unlisted" path pointer message)
                        | Some listed ->
                            if byteLength value.Raw <> listed.OriginalBytes then
                                findings.Add(
                                    finding
                                        rule
                                        path
                                        pointer
                                        (sprintf "the filler is %d bytes but originalBytes is %d" (byteLength value.Raw) listed.OriginalBytes)
                                )

                    if classification.Prose.ContainsKey pointer then
                        if not (isFiller value.Raw) then
                            findings.Add(finding "corpus-guard.prose" path pointer "a prose leaf is not filler")
                        else
                            requireFillerEntry "corpus-guard.prose" "a prose leaf has no prose entry"
                    elif classification.UserText.Contains pointer then
                        if not (List.exists ((=) value.Raw) rules.Prompts) then
                            if isFiller value.Raw then
                                requireFillerEntry "corpus-guard.prose" "a user-turn filler leaf has no prose entry"
                            else
                                findings.Add(
                                    finding
                                        "corpus-guard.prose-user-text"
                                        path
                                        pointer
                                        "a user-turn text leaf is neither a scripted prompt nor filler"
                                )
                        elif fillerEntry.IsSome then
                            findings.Add(finding "corpus-guard.prose" path pointer "a scripted prompt leaf has a prose entry")
                    elif classification.ToolResult.Contains pointer then
                        if not (leafPasses rules.Vocabulary value.Text) then
                            if isFiller value.Raw then
                                requireFillerEntry "corpus-guard.prose" "a tool_result filler leaf has no prose entry"
                            else
                                findings.Add(
                                    finding
                                        "corpus-guard.prose-tool-result"
                                        path
                                        pointer
                                        "a tool_result text leaf fails the token rule and is not filler"
                                )
                    else
                        match entry with
                        | Some _ ->
                            findings.Add(finding "corpus-guard.prose" path pointer "a prose entry points at a leaf that is not prose")
                        | None ->
                            if byteLength value.Raw > 200 && not (isFiller value.Raw) && not (allowed.Contains value.Raw) then
                                findings.Add(
                                    finding
                                        "corpus-guard.prose-unlisted"
                                        path
                                        pointer
                                        (sprintf "a %d-byte string leaf is neither filler nor a committed text" (byteLength value.Raw))
                                )

                for entry in prose do
                    if not (paths |> List.contains entry.File) then
                        findings.Add(finding "corpus-guard.prose" entry.File entry.Pointer "a prose entry names a file that is not committed")
                    elif entry.File = path && not (committedPointers.Contains entry.Pointer) then
                        findings.Add(finding "corpus-guard.prose" entry.File entry.Pointer "a prose entry points at no existing leaf")

        List.ofSeq findings
