namespace Ghcp.Harness

/// The Q4 redaction rules shared by the capture driver and `corpus-guard`: which leaves are Anthropic prose,
/// which are client-injected text, which are image payloads, and which strings are run-time values.
module CorpusRedaction =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.Text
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

    type Rules =
        { /// Ordinal replacements applied to every kept string leaf, longest search first.
          Substitutions: (string * string) list
          Vocabulary: Set<string>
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
    let isFillerToken (token: string) = token = "ghcp-filler"

    let private delimiters = set [ '"'; '\''; '`'; '('; ')'; '<'; '>'; '['; ']'; '{'; '}'; ','; ';'; '='; '|' ]

    let private trimmedTrailing = set [ '.'; ':'; '!'; '?' ]

    /// Splits a leaf into tokens at Unicode whitespace and the delimiter set, trimming trailing punctuation.
    let tokens (value: string) : string list =
        let builder = StringBuilder()
        let result = ResizeArray<string>()
        let flush () =
            let token = builder.ToString().TrimEnd('.', ':', '!', '?')
            if token.Length > 0 then
                result.Add token
            builder.Clear() |> ignore

        for rune in value.EnumerateRunes() do
            if Rune.IsWhiteSpace rune || (rune.IsBmp && delimiters.Contains(char rune.Value)) then
                flush ()
            else
                builder.Append(rune.ToString()) |> ignore

        flush ()
        List.ofSeq result

    let private parsesAsNumber (text: string) =
        let mutable parsed = 0.0
        Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, &parsed)

    /// A token passes the vocabulary rule: a scratch word, a number, a workspace path, or a filler word.
    let tokenPasses (vocabulary: Set<string>) (token: string) : bool =
        isFillerToken token
        || parsesAsNumber token
        || vocabulary.Contains token
        || token.StartsWith(ProjectRoot, StringComparison.Ordinal)
        || ((token.EndsWith("\u2192", StringComparison.Ordinal) || token.EndsWith("->", StringComparison.Ordinal))
            && parsesAsNumber(token.Substring(0, token.Length - (if token.EndsWith("\u2192", StringComparison.Ordinal) then 1 else 2))))

    let leafPasses (vocabulary: Set<string>) (value: string) : bool =
        tokens value |> List.forall (tokenPasses vocabulary)

    type Classification =
        { Prose: Map<string, string>
          UserText: Set<string>
          ToolResult: Set<string>
          Images: Set<string> }

    let private blockTypeAt (root: Node) (segments: string list) =
        match tryStringAt (segments @ [ "type" ]) root with
        | Some value -> value
        | None -> ""

    let private isUserRole (root: Node) (segments: string list) =
        String.Equals(tryStringAt (segments @ [ "role" ]) root |> Option.defaultValue "", "user", StringComparison.Ordinal)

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

    let substitute (rules: Rules) (value: string) : string =
        rules.Substitutions
        |> List.fold (fun (text: string) (search, replacement) ->
            if search.Length = 0 || not (text.Contains(search, StringComparison.Ordinal)) then
                text
            else
                text.Replace(search, replacement, StringComparison.Ordinal))
            value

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
                let fill () =
                    let filled = filler (byteLength value)
                    prose.Add
                        { File = file
                          Pointer = pointer
                          OriginalSha256 = sha256OfString value
                          OriginalBytes = byteLength value }
                    blocks <- blocks + 1
                    Some filled
                let replacement =
                    if classification.Images.Contains pointer then
                        Some rules.PngBase64
                    elif classification.Prose.ContainsKey pointer then
                        fill ()
                    elif classification.UserText.Contains pointer && not (List.contains value rules.Prompts) then
                        fill ()
                    elif classification.ToolResult.Contains pointer && not (leafPasses rules.Vocabulary value) then
                        fill ()
                    else
                        // The token rule is judged on the value that will be committed, so the guard can mirror it
                        // without ever seeing the raw text: substitute first, then decide.
                        let substituted = substitute rules value

                        if classification.ToolResult.Contains pointer && not (leafPasses rules.Vocabulary substituted) then
                            fill ()
                        elif not (String.Equals(substituted, value, StringComparison.Ordinal)) then
                            Some substituted
                        else
                            None
                match replacement with
                | Some replaced -> String replaced
                | None -> String value
            | other -> other

        let redacted = walk [] root

        if not (structurallyEqual root redacted) then
            Error [ sprintf "%s: the redacted tree is not structurally identical to the raw tree" file ]
        else
            let substitutedLeaves =
                strings [] redacted
                |> List.choose (fun (segments, value) ->
                    if classification.Prose.ContainsKey(pointer segments)
                       || classification.Images.Contains(pointer segments)
                       || classification.UserText.Contains(pointer segments)
                       || classification.ToolResult.Contains(pointer segments) then
                        None
                    else
                        Some value)

            let leaked =
                [ for search, _ in rules.Substitutions do
                      if search.Length > 0 then
                          for leaf in substitutedLeaves do
                              if leaf.Contains(search, StringComparison.Ordinal) then
                                  yield sprintf "%s: a leaf still contains a run-time value" file ]
                |> List.distinct

            if not leaked.IsEmpty then
                Error leaked
            else
                Ok
                    { Body = encode redacted
                      Prose = List.ofSeq prose
                      ProseBlocks = blocks }

