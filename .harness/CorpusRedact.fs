namespace Ghcp.Harness

/// `corpus-redact --json <path>`: the redactor's own structural proofs, so the codec tests can assert the
/// production rules without a second redactor implementation.
module CorpusRedact =

    open System
    open System.IO
    open System.Text
    open System.Text.Json
    open CorpusJson
    open CorpusRedaction

    let private proofRoot = "/tmp/ghcp-redact-proof"

    let private proofRules () =
        { Substitutions =
            [ proofRoot + "/project", ProjectRoot
              proofRoot, HomeRoot
              "proof-key-1234", Redacted ]
          Vocabulary =
              parse (Encoding.UTF8.GetBytes """["plain","prompt","filler"]""")
              |> strings []
              |> List.map (fun (_, leaf) -> leaf.Text)
              |> Set.ofList
          Prompts = [ "plain prompt" ]
          PngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==" }

    let private bytes (text: string) = Encoding.UTF8.GetBytes text

    let private identity () =
        let body =
            """{"model":"claude-sonnet-5","max_tokens":8,"messages":[{"role":"user","content":[{"type":"text","text":"plain prompt"}]}]}"""

        match redact (proofRules ()) "probe.json" (bytes body) with
        | Error findings -> false, String.Join("; ", findings)
        | Ok redaction ->
            let same = sha256 redaction.Body = sha256 (bytes body)
            same, sprintf "%d bytes in, %d bytes out, %d prose entries" (bytes body).Length redaction.Body.Length (List.length redaction.Prose)

    let private structure () =
        let fillerText = filler 300
        // A non-filler tool description proves the redactor fills it instead of leaving it verbatim: the
        // raw leaf is 200 bytes, so a byte-length-only check cannot tell the two apart.
        let description = System.String('d', 200)
        let nested = filler 120

        let body =
            sprintf
                """{"model":"claude-sonnet-5","system":[{"type":"text","text":"%s"},{"type":"text","text":"cache","cache_control":{"type":"ephemeral"}}],"tools":[{"name":"Read","description":"%s","input_schema":{"type":"object","properties":{"p":{"type":"string","description":"%s"}}}}],"messages":[{"role":"user","content":[{"type":"text","text":"plain prompt"},{"type":"text","text":"other text"},{"type":"tool_result","tool_use_id":"toolu_1","content":[{"type":"text","text":"1\tsample project\n2\tgreeting line one\n3\tgreeting line two"}]}]}]}"""
                fillerText
                description
                nested

        match redact (proofRules ()) "probe.json" (bytes body) with
        | Error findings -> false, String.Join("; ", findings)
        | Ok redaction ->
            let raw = parse (bytes body)
            let redacted = parse redaction.Body

            let cachePlacement =
                match redacted with
                | Object properties ->
                    match properties |> List.tryFind (fun (name, _) -> name.Raw = "system") with
                    | Some(_, Array items) ->
                        match List.tryItem 1 items with
                        | Some(Object members) -> members |> List.exists (fun (name, _) -> name.Raw = "cache_control")
                        | _ -> false
                    | _ -> false
                | _ -> false

            let filled =
                match tryStringAt [ "tools"; "0"; "description" ] redacted with
                | Some value -> byteLength value.Raw = 200 && isFiller value.Raw
                | None -> false

            // A real `Read` result is tab- and newline-bearing client text: the rule is judged on the node that
            // will be written, so the proof fails if the redactor ever has to re-encode the leaf as a JSON string.
            let toolResultFilled =
                let pointer = [ "messages"; "0"; "content"; "2"; "content"; "0"; "text" ]

                match tryStringAt pointer raw, tryStringAt pointer redacted with
                | Some original, Some filled -> not (String.Equals(original.Raw, filled.Raw, StringComparison.Ordinal))
                | _ -> false

            // The structural check itself must reject a mismatched tree, not merely be present in the source.
            let structuralRejection =
                match structureErrors (parse (bytes """{"a":"1"}""")) (parse (bytes """{"a":2}""")) with
                | _ :: _ -> true
                | [] -> false

            let passed =
                structurallyEqual raw redacted && cachePlacement && filled && toolResultFilled
                && structuralRejection && redaction.ProseBlocks >= 3

            passed,
            sprintf
                "%d prose blocks, cache_control kept=%b, description 200 bytes=%b, tab-and-newline tool_result filled=%b, structural rejection=%b"
                redaction.ProseBlocks
                cachePlacement
                filled
                toolResultFilled
                structuralRejection

    let private substitution () =
        let body =
            sprintf
                """{"model":"claude-sonnet-5","max_tokens":8,"messages":[{"role":"user","content":[{"type":"text","text":"plain prompt"}]},{"role":"assistant","content":[{"type":"tool_use","id":"toolu_1","name":"Read","input":{"file_path":"%s/project/src/main.cs"}}]}],"system":"%s/system-prompt.md"}"""
                proofRoot
                proofRoot

        match redact (proofRules ()) "probe.json" (bytes body) with
        | Error findings -> false, String.Join("; ", findings)
        | Ok redaction ->
            // The proof reads the redacted tree, not its text: the tool path is a leaf and the run-time root is
            // searched for in every leaf.
            let redactedTree = parse redaction.Body

            let substituted =
                match tryStringAt [ "messages"; "1"; "content"; "0"; "input"; "file_path" ] redactedTree with
                | Some leaf -> String.Equals(leaf.Raw, ProjectRoot + "/src/main.cs", StringComparison.Ordinal)
                | None -> false

            let leaked =
                strings [] redactedTree |> List.exists (fun (_, leaf) -> ParsedText.containsNeedle (leaf.Text, proofRoot))

            substituted && not leaked, sprintf "substituted=%b leaked-run-time-value=%b" substituted leaked

    let run (root: string) (arguments: string list) : int =
        let jsonPath =
            match arguments with
            | [ "--json"; path ] -> Some(Path.GetFullPath(path, root))
            | [] -> None
            | _ ->
                Console.Error.WriteLine "corpus-redact: usage: corpus-redact [--json <path>]"
                None

        let cases =
            let ofProof name proof =
                let passed, detail = proof
                name, passed, detail

            [ ofProof "identity" (identity ())
              ofProof "structure" (structure ())
              ofProof "substitution" (substitution ()) ]

        let failed = cases |> List.filter (fun (_, passed, _) -> not passed)

        match jsonPath with
        | Some path ->
            let buffer = new MemoryStream()

            using (new Utf8JsonWriter(buffer)) (fun writer ->
                writer.WriteStartObject()
                writer.WriteNumber("schema", 1)
                writer.WriteStartArray("cases")
                for name, passed, detail in cases do
                    writer.WriteStartObject()
                    writer.WriteString("name", name)
                    writer.WriteBoolean("passed", passed)
                    writer.WriteString("detail", detail)
                    writer.WriteEndObject()
                writer.WriteEndArray()
                writer.WriteEndObject()
                writer.Flush())

            let directory = Path.GetDirectoryName path

            if not (String.IsNullOrEmpty directory) then
                Directory.CreateDirectory directory |> ignore

            File.WriteAllBytes(path, buffer.ToArray())
        | None ->
            for name, passed, detail in cases do
                printfn "%s %s (%s)" (if passed then "PASS" else "FAIL") name detail

        if failed.IsEmpty then 0 else 1
