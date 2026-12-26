namespace Ghcp.Harness

/// The Q4 redaction rules shared by the capture driver and `corpus-guard`: which leaves are Anthropic prose,
/// which are client-injected text, which are image payloads, and which strings are run-time values.
module CorpusRedaction =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.Text
    open System.Text.Json
    open CorpusJson

    [<Literal>]
    let ProjectRoot = "/workspace/project"

    [<Literal>]
    let HomeRoot = "/home/user"

    [<Literal>]
    let UserName = "user"

    [<Literal>]
    let HostName = "host.invalid"

    [<Literal>]
    let Redacted = "REDACTED"

    /// The single substitution for every scratch-repo commit id.
    let FixedSha = System.String('0', 40)

    /// A scratch-repo commit id on its way to the substitution table: the realized text of a captured line, wrapped
    /// once by the reviewed key constructor and unwrapped only where the table is built.
    [<Struct>]
    type SubstitutionKey = private SubstitutionKey of string

    /// The one reviewed consumer of the parsed-text unwrap besides a gated parser. The analyzer pins this module,
    /// this member and this file, and allows the call only from the scratch-SHA collector.
    let substitutionKey (text: string) : SubstitutionKey = SubstitutionKey text

    /// The keys as the substitutions the redaction table expects: every scratch id becomes the fixed placeholder.
    let keyedSubstitutions (keys: SubstitutionKey list) : (string * string) list =
        keys |> List.map (fun (SubstitutionKey value) -> value, FixedSha)

    type Rules =
        { /// Ordinal replacements applied to every kept string leaf, longest search first.
          Substitutions: (string * string) list
          Vocabulary: Set<ParsedText>
          Prompts: string list
          PngBase64: string }

    type ProseEntry =
        { File: string
          Pointer: string
          OriginalSha256: string
          OriginalBytes: int }

    type Redaction =
        { Body: byte[]
          Prose: ProseEntry list
          ProseBlocks: int }

    /// A token that is pure filler carries no client content.
    let isFillerToken (token: ParsedText) = ParsedText.equals (token, RuleTable.fillerToken)

    let private parsesAsNumber (text: ParsedText) =
        let mutable parsed = 0.0
        Double.TryParse(ParsedText.toParserInput text, NumberStyles.Float, CultureInfo.InvariantCulture, &parsed)

    /// A token passes the vocabulary rule: a scratch word, a number, a workspace path, or a filler word.
    let rec tokenPasses (vocabulary: Set<ParsedText>) (token: ParsedText) : bool =
        // `left -> right` and `left → right` count as a number prefix when the left side parses; the remainder
        // has to pass this same rule, exactly as the pre-migration scan required.
        let arrowNumber (marker: RuleText) =
            match ParsedText.tokens (token, marker) with
            | [ left; right ] -> parsesAsNumber left && (ParsedText.length right = 0 || tokenPasses vocabulary right)
            | _ -> false

        isFillerToken token
        || parsesAsNumber token
        || vocabulary.Contains token
        || ParsedText.startsWith (token, RuleTable.workspaceProjectRoot)
        || arrowNumber RuleTable.arrow
        || arrowNumber RuleTable.hyphenArrow

    let leafPasses (vocabulary: Set<ParsedText>) (value: ParsedText) : bool =
        ParsedText.scannedTokens value |> List.forall (tokenPasses vocabulary)

    type Classification =
        { Prose: Map<string, string>
          UserText: Set<string>
          ToolResult: Set<string>
          Images: Set<string> }

    let private blockTypeAt (root: Node) (segments: string list) =
        match tryStringAt (segments @ [ "type" ]) root with
        | Some value -> value.Raw
        | None -> ""

    let private isUserRole (root: Node) (segments: string list) =
        String.Equals(
            tryStringAt (segments @ [ "role" ]) root |> Option.map (fun leaf -> leaf.Raw) |> Option.defaultValue "",
            "user",
            StringComparison.Ordinal
        )

    let private isImageData (root: Node) (segments: string list) =
        match List.rev segments with
        | "data" :: "source" :: _ -> blockTypeAt root (segments |> List.take (List.length segments - 2)) = "image"
        | _ -> false

    /// The payload of `input_schema` is walked: every `description` member under it is prose.
    let private isExplicitProse (segments: string list) =
        match segments with
        | [ "system" ] -> true
        | [ "system"; _; "text" ] -> true
        | [ "tools"; _; "description" ] -> true
        | "tools" :: _ :: "input_schema" :: rest when not rest.IsEmpty -> List.last rest = "description"
        // Client-injected identifiers: the CLI stamps them per host, so they are filled like other client text.
        | [ "metadata"; "user_id" ] -> true
        | [ "metadata"; "session_id" ] -> true
        | _ -> false

    /// Classifies every string leaf that the rules treat specially. The guard mirrors this.
    let classify (root: Node) : Classification =
        let prose = Dictionary<string, string>(StringComparer.Ordinal)
        let userText = HashSet<string>(StringComparer.Ordinal)
        let toolResult = HashSet<string>(StringComparer.Ordinal)
        let images = HashSet<string>(StringComparer.Ordinal)

        for segments, _ in strings [] root do
            let pointer = pointer segments
            if isImageData root segments then
                images.Add pointer |> ignore
            elif isExplicitProse segments then
                prose.[pointer] <- "prose"
            else
                match segments with
                | [ "messages"; message; "content" ] when isUserRole root [ "messages"; message ] ->
                    userText.Add pointer |> ignore
                | [ "messages"; message; "content"; _; "text" ] when isUserRole root [ "messages"; message ] ->
                    userText.Add pointer |> ignore
                | [ "messages"; message; "content"; block; "content" ] when blockTypeAt root [ "messages"; message; "content"; block ] = "tool_result" ->
                    toolResult.Add pointer |> ignore
                | [ "messages"; message; "content"; block; "content"; _; "text" ] when blockTypeAt root [ "messages"; message; "content"; block ] = "tool_result" ->
                    toolResult.Add pointer |> ignore
                | _ -> ()

        { Prose = prose |> Seq.map (fun pair -> pair.Key, pair.Value) |> Map.ofSeq
          UserText = Set.ofSeq userText
          ToolResult = Set.ofSeq toolResult
          Images = Set.ofSeq images }

    let substitute (rules: Rules) (value: ParsedText) : string =
        let substitutions = rules.Substitutions |> List.filter (fun (search, _) -> search.Length > 0)
        ParsedText.replacedNeedles (value, substitutions)

    /// The structural check shared by the redactor and its proof: the raw and redacted trees must have the same
    /// property names in the same order, the same array lengths and the same leaf kinds.
    let structureErrors (raw: Node) (redacted: Node) : string list =
        if structurallyEqual raw redacted then [] else [ "the redacted tree is not structurally identical to the raw tree" ]

    /// Redacts one recorded body. `file` is the corpus-relative path the prose entries name.
    let redact (rules: Rules) (file: string) (raw: byte[]) : Result<Redaction, string list> =
        let root = parse raw
        let classification = classify root
        let prose = ResizeArray<ProseEntry>()
        let mutable blocks = 0

        let rec walk (segments: string list) (node: Node) : Node =
            match node with
            | Object properties -> Object(properties |> List.map (fun (name, value) -> name, walk (segments @ [ escapeSegment name ]) value))
            | Array items -> Array(items |> List.mapi (fun index item -> walk (segments @ [ string index ]) item))
            | String value ->
                let pointer = pointer segments
                let raw = value.Raw
                let fill () =
                    let filled = filler (byteLength raw)
                    prose.Add
                        { File = file
                          Pointer = pointer
                          OriginalSha256 = sha256OfString raw
                          OriginalBytes = byteLength raw }
                    blocks <- blocks + 1
                    Some filled
                let replacement =
                    if classification.Images.Contains pointer then
                        Some rules.PngBase64
                    elif classification.Prose.ContainsKey pointer then
                        fill ()
                    elif classification.UserText.Contains pointer && not (List.contains raw rules.Prompts) then
                        fill ()
                    elif classification.ToolResult.Contains pointer && not (leafPasses rules.Vocabulary value.Text) then
                        fill ()
                    else
                        // The token rule is judged on the value that will be committed, so the guard can mirror it
                        // without ever seeing the raw text: substitute first, then decide.
                        let substituted = substitute rules value.Text

                        // The rule is judged on the node that will be written, so a raw tab, quote or backslash
                        // never has to survive JSON string encoding: the committed text is the parsed text.
                        let judged =
                            match parse (encode (String { value with Raw = substituted })) with
                            | String leaf -> Some leaf.Text
                            | _ -> None

                        if classification.ToolResult.Contains pointer
                           && (match judged with
                               | Some text -> not (leafPasses rules.Vocabulary text)
                               | None -> true) then
                            fill ()
                        elif not (String.Equals(substituted, raw, StringComparison.Ordinal)) then
                            Some substituted
                        else
                            None
                match replacement with
                // A substituted leaf keeps the text it was classified by; only the realized bytes are written back.
                | Some replaced -> String { value with Raw = replaced }
                | None -> String value
            | other -> other

        let redacted = walk [] root

        let errors = structureErrors root redacted

        if not (List.isEmpty errors) then
            Error [ for message in errors -> sprintf "%s: %s" file message ]
        else
            // The check reads the bytes that will be written, not the tree that was walked: re-parsing the encoded
            // body makes every leaf carry the text the corpus will hold.
            let written = parse (encode redacted)
            let leaked =
                [ for search, _ in rules.Substitutions do
                      if search.Length > 0 then
                          for _, leaf in strings [] written do
                              if ParsedText.containsNeedle (leaf.Text, search) then
                                  yield sprintf "%s: a leaf still contains a run-time value" file ]
                |> List.distinct

            if not leaked.IsEmpty then
                Error leaked
            else
                Ok
                    { Body = encode redacted
                      Prose = List.ofSeq prose
                      ProseBlocks = blocks }

