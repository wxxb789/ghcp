namespace Ghcp.Harness

/// `corpus-guard`: the four checks over the committed recorded corpus. It parses every file with
/// System.Text.Json, never with a regex, and it shares the redactor's classifier and tokenizer so the guard
/// and the driver cannot drift.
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

    type Finding =
        { Rule: string
          Path: string
          Pointer: string
          Message: string }

    type Report =
        { RealUnique: int
          AllUnique: int
          Files: int
          Findings: Finding list }

    let corpusDirectory (root: string) =
        Path.Combine(root, "tests", "Ghcp.CodecTests", "Fixtures", "Corpus")

    let private finding rule path pointer message =
        { Rule = rule
          Path = path
          Pointer = pointer
          Message = message }

    let private relative (corpus: string) (path: string) =
        Path.GetRelativePath(corpus, path).Replace('\\', '/')

    let private isSidecar (path: string) =
        let name = Path.GetFileName path
        name.EndsWith(".meta.json", StringComparison.Ordinal)
        || name.EndsWith(".oracle.json", StringComparison.Ordinal)
        || name.EndsWith(".out.chat.json", StringComparison.Ordinal)

    let private requestFiles (directory: string) =
        if Directory.Exists directory then
            Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
            |> Seq.filter (fun path -> not (isSidecar path))
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> List.ofSeq
        else
            []

    let private allCorpusFiles (corpus: string) =
        Directory.EnumerateFiles(corpus, "*", SearchOption.AllDirectories)
        |> Seq.map (relative corpus)
        |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
        |> List.ofSeq

    let private distinctDigests (paths: string list) =
        paths |> List.map (fun path -> sha256 (File.ReadAllBytes path)) |> List.distinct |> List.length

    // ------------------------------------------------------------- manifest

    let private manifestFindings (corpus: string) (manifest: Node) : Finding list =
        let findings = ResizeArray<Finding>()
        let add field message = findings.Add(finding ("corpus-guard.manifest." + field) "corpus-manifest.json" field message)

        let text (segments: string list) =
            match tryStringAt segments manifest with
            | Some value -> value
            | None -> ""

        let number (segments: string list) = tryNumberAt segments manifest

        let name = text [ "cliPackage"; "name" ]
        let version = text [ "cliPackage"; "version" ]

        if text [ "producer" ] <> name + "@" + version then
            add "producer" (sprintf "producer %s is not %s@%s" (text [ "producer" ]) name version)

        match tryStringAt [ "scratchDeleted" ] manifest with
        | Some _ -> add "scratchDeleted" "scratchDeleted must be a boolean, not a string"
        | None ->
            let deleted =
                match manifest with
                | Object properties ->
                    properties
                    |> List.tryFind (fun (property, _) -> property = "scratchDeleted")
                    |> Option.map (fun (_, value) ->
                        match value with
                        | Bool flag -> flag
                        | _ -> false)
                    |> Option.defaultValue false
                | _ -> false

            if not deleted then
                add "scratchDeleted" "scratchDeleted is not true"

        let pinPath = Path.Combine(corpus, "capture", "cli-pin.json")

        if not (File.Exists pinPath) then
            add "cliPackage.version" "capture/cli-pin.json is missing"
        else
            use pin = JsonDocument.Parse(File.ReadAllBytes pinPath)

            let pinned =
                match pin.RootElement.TryGetProperty "version" with
                | true, value when value.ValueKind = JsonValueKind.String -> value.GetString() |> Option.ofObj |> Option.defaultValue ""
                | _ -> ""

            if pinned <> version then
                add "cliPackage.version" (sprintf "cliPackage.version %s is not the pinned %s" version pinned)

        if text [ "os" ] <> "linux" then
            add "os" (sprintf "os is %s, not linux" (text [ "os" ]))

        if not ((text [ "rid" ]).StartsWith("linux-", StringComparison.Ordinal)) then
            add "rid" (sprintf "rid %s does not start with linux-" (text [ "rid" ]))

        let method = text [ "enforcement"; "method" ]

        if method <> "unshare-net" && method <> "container-network-none" then
            add "enforcement.method" (sprintf "enforcement.method %s is not an enforced method" method)

        match number [ "enforcement"; "uid" ] with
        | Some uid when uid > 0 -> ()
        | _ -> add "enforcement.uid" "enforcement.uid is not a positive integer"

        let interfaces =
            match tryStringAt [ "enforcement"; "interfacesUp"; "0" ] manifest with
            | Some first ->
                let rec collect index =
                    match tryStringAt [ "enforcement"; "interfacesUp"; string index ] manifest with
                    | Some value -> value :: collect (index + 1)
                    | None -> []

                collect 0
            | None -> []

        if interfaces <> [ "lo" ] then
            add "enforcement.interfacesUp" (sprintf "interfacesUp is [%s], not [lo]" (String.Join(", ", interfaces)))

        if text [ "enforcement"; "egressProbe"; "target" ] <> "192.0.2.1:9" then
            add "enforcement.egressProbe" "the egress probe target is not 192.0.2.1:9"

        let result = text [ "enforcement"; "egressProbe"; "result" ]

        if result <> "unreachable" && result <> "timeout" && result <> "refused" then
            add "enforcement.egressProbe" (sprintf "the egress probe result %s is not a denial" result)

        match number [ "workflowRunId" ] with
        | Some runId when runId > 0 -> ()
        | _ -> add "workflowRunId" "workflowRunId is not a positive integer"

        match manifest with
        | Object properties ->
            match properties |> List.tryFind (fun (property, _) -> property = "ignoredRequests") with
            | Some(_, Array entries) ->
                for entry in entries do
                    let entryMethod =
                        match entry with
                        | Object members ->
                            members |> List.tryFind (fun (property, _) -> property = "method")
                            |> Option.bind (fun (_, value) ->
                                match value with
                                | String text -> Some text
                                | _ -> None)
                        | _ -> None

                    let entryPath =
                        match entry with
                        | Object members ->
                            members |> List.tryFind (fun (property, _) -> property = "path")
                            |> Option.bind (fun (_, value) ->
                                match value with
                                | String text -> Some text
                                | _ -> None)
                        | _ -> None

                    // Only the two listed root probes may appear, each at most once (2026-12-24 operator decision).
                    let listedRootProbe = (entryMethod = Some "GET" || entryMethod = Some "HEAD") && entryPath = Some "/"

                    if not listedRootProbe then
                        add
                            "ignoredRequests"
                            (sprintf
                                "ignoredRequests lists %s %s; only GET / and HEAD / are allowed"
                                (defaultArg entryMethod "")
                                (defaultArg entryPath ""))

                    // The manifest copies the run's counter; a fabricated or zero count is not provenance.
                    let entryCount =
                        match entry with
                        | Object members ->
                            members
                            |> List.tryFind (fun (property, _) -> property = "count")
                            |> Option.bind (fun (_, value) ->
                                match value with
                                | Number raw ->
                                    match Int32.TryParse raw with
                                    | true, parsed -> Some parsed
                                    | _ -> None
                                | _ -> None)
                        | _ -> None

                    match entryCount with
                    | Some parsed when parsed > 0 -> ()
                    | _ ->
                        add
                            "ignoredRequests"
                            (sprintf
                                "ignoredRequests lists %s %s with count %s; the count must be a positive integer"
                                (defaultArg entryMethod "")
                                (defaultArg entryPath "")
                                (defaultArg entryCount 0 |> string))

                    match entryMethod with
                    | Some method ->
                        let occurrences =
                            entries
                            |> List.filter (fun candidate ->
                                match candidate with
                                | Object members ->
                                    members
                                    |> List.exists (fun (property, value) ->
                                        property = "method"
                                        && (match value with
                                            | String text -> String.Equals(text, method, StringComparison.Ordinal)
                                            | _ -> false))
                                | _ -> false)
                            |> List.length

                        if occurrences > 1 then
                            add "ignoredRequests" (sprintf "ignoredRequests lists %s more than once" method)
                    | None -> ()
            | _ -> add "ignoredRequests" "ignoredRequests is not an array"

            let promptsSha =
                match properties |> List.tryFind (fun (property, _) -> property = "promptsSha256") with
                | Some(_, String value) -> Some value
                | _ -> None

            let promptsPath = Path.Combine(corpus, "capture", "prompts.json")

            if not (File.Exists promptsPath) then
                add "promptsSha256" "capture/prompts.json is missing"
            else
                let digest = sha256 (File.ReadAllBytes promptsPath)

                if promptsSha <> Some digest then
                    add "promptsSha256" "promptsSha256 does not match capture/prompts.json"
        | _ -> add "manifest" "the manifest is not an object"

        // files: every claude-code file exactly once with a matching digest
        let listed =
            match manifest with
            | Object properties ->
                match properties |> List.tryFind (fun (property, _) -> property = "files") with
                | Some(_, Array entries) ->
                    entries
                    |> List.choose (fun entry ->
                        match entry with
                        | Object members ->
                            let file =
                                members |> List.tryFind (fun (property, _) -> property = "path")
                                |> Option.bind (fun (_, value) ->
                                    match value with
                                    | String text -> Some text
                                    | _ -> None)

                            let digest =
                                members |> List.tryFind (fun (property, _) -> property = "sha256")
                                |> Option.bind (fun (_, value) ->
                                    match value with
                                    | String text -> Some text
                                    | _ -> None)

                            match file, digest with
                            | Some path, Some hash -> Some(path, hash)
                            | _ -> None
                        | _ -> None)
                | _ -> []
            | _ -> []

        // Request files only: a `.meta.`/`.oracle.`/`.out.` sidecar is not a recorded request, exactly as
        // `realUnique` already excludes it.
        let claudeCode =
            requestFiles (Path.Combine(corpus, "messages", "claude-code")) |> List.map (relative corpus)

        let listedPaths = listed |> List.map fst

        for path in claudeCode do
            if not (List.contains path listedPaths) then
                add "files" (sprintf "%s is not listed in files" path)

        if List.length listedPaths <> List.length (List.distinct listedPaths) then
            add "files" "files lists a path more than once"

        for path, digest in listed do
            let absolute = Path.Combine(corpus, path.Replace('/', Path.DirectorySeparatorChar))

            if not (File.Exists absolute) then
                add "files" (sprintf "files names missing path %s" path)
            elif sha256 (File.ReadAllBytes absolute) <> digest then
                add "files" (sprintf "the sha256 of %s does not match the manifest" path)

        // counts equal the per-folder request-file counts (sidecars are never counted)
        match manifest with
        | Object properties ->
            match properties |> List.tryFind (fun (property, _) -> property = "counts") with
            | Some(_, Object counts) ->
                for folder, value in counts do
                    let actual = requestFiles (Path.Combine(corpus, folder.Replace('/', Path.DirectorySeparatorChar))) |> List.length

                    let expected =
                        match value with
                        | Number raw ->
                            match Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture) with
                            | true, parsed -> parsed
                            | _ -> -1
                        | _ -> -1

                    if actual <> expected then
                        add "counts" (sprintf "counts.%s is %d but %d request files are committed" folder expected actual)
            | _ -> add "counts" "counts is not an object"
        | _ -> ()

        // prose is non-empty when a claude-code file carries system or tools
        let carriesProse =
            claudeCode
            |> List.exists (fun path ->
                let node =
                    try
                        Some(parse (File.ReadAllBytes(Path.Combine(corpus, path.Replace('/', Path.DirectorySeparatorChar)))))
                    with _ ->
                        None

                match node with
                | Some(Object properties) ->
                    properties
                    |> List.exists (fun (property, value) ->
                        match property, value with
                        | "system", Null -> false
                        | "system", _ -> true
                        | "tools", Array [] -> false
                        | "tools", _ -> true
                        | _ -> false)
                | _ -> false)

        let proseCount =
            match manifest with
            | Object properties ->
                match properties |> List.tryFind (fun (property, _) -> property = "prose") with
                | Some(_, Array entries) -> List.length entries
                | _ -> 0
            | _ -> 0

        if carriesProse && proseCount = 0 then
            add "prose" "prose is empty although a claude-code file carries system or tools"

        List.ofSeq findings

    // ---------------------------------------------------------------- prose

    let private leafStrings (path: string) : string list =
        if not (File.Exists path) then
            []
        else
            let text = File.ReadAllText path

            try
                strings [] (parse (Encoding.UTF8.GetBytes text)) |> List.map snd
            with _ ->
                []

    /// Every committed text a string leaf may equal verbatim: prompts, the response script, the vocabulary.
    let private promptsAndScript (corpus: string) : Set<string> =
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

    let private proseFindings (corpus: string) (rules: Rules) (prose: ProseEntry list) (paths: string list) : Finding list =
        let findings = ResizeArray<Finding>()
        let allowed = promptsAndScript corpus

        for path in paths do
            let node =
                try
                    Some(parse (File.ReadAllBytes(Path.Combine(corpus, path.Replace('/', Path.DirectorySeparatorChar)))))
                with _ ->
                    None

            match node with
            | None -> ()
            | Some root ->
                let classification = classify root

                let entryFor (pointer: string) =
                    prose |> List.tryFind (fun entry -> entry.File = path && entry.Pointer = pointer)

                for segments, value in strings [] root do
                    let pointer = pointer segments
                    let entry = entryFor pointer

                    let fillerEntry = if isFiller value then entry else None

                    let requireFillerEntry (rule: string) (message: string) =
                        match entry with
                        | None -> findings.Add(finding "corpus-guard.prose-unlisted" path pointer message)
                        | Some listed ->
                            if byteLength value <> listed.OriginalBytes then
                                findings.Add(
                                    finding
                                        rule
                                        path
                                        pointer
                                        (sprintf "the filler is %d bytes but originalBytes is %d" (byteLength value) listed.OriginalBytes)
                                )

                    if classification.Prose.ContainsKey pointer then
                        if not (isFiller value) then
                            findings.Add(finding "corpus-guard.prose" path pointer "a prose leaf is not filler")
                        else
                            requireFillerEntry "corpus-guard.prose" "a prose leaf has no prose entry"
                    elif classification.UserText.Contains pointer then
                        if not (List.exists ((=) value) rules.Prompts) then
                            if isFiller value then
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
                        if not (leafPasses rules.Vocabulary value) then
                            if isFiller value then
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
                            if byteLength value > 200 && not (isFiller value) && not (allowed.Contains value) then
                                findings.Add(
                                    finding
                                        "corpus-guard.prose-unlisted"
                                        path
                                        pointer
                                        (sprintf "a %d-byte string leaf is neither filler nor a committed text" (byteLength value))
                                )

                for entry in prose do
                    if not (paths |> List.contains entry.File) then
                        findings.Add(finding "corpus-guard.prose" entry.File entry.Pointer "a prose entry names a file that is not committed")
                    elif
                        entry.File = path
                        && ((match tryStringAt (segments entry.Pointer) root with
                             | Some _ -> false
                             | None -> true))
                    then
                        findings.Add(finding "corpus-guard.prose" entry.File entry.Pointer "a prose entry points at no existing leaf")

        List.ofSeq findings

    // -------------------------------------------------------------- content

    /// Built by concatenation on purpose: no credential-shaped literal is committed.
    let private keyPrefixes =
        [ "sk" + "-ant-api"
          "sk" + "-ant-"
          "gh" + "p_"
          "gh" + "o_"
          "gh" + "u_"
          "github" + "_pat_"
          "AK" + "IA"
          "xo" + "xb-"
          "AI" + "za" ]

    let private allowedHosts =
        set [ "localhost"; "host.invalid"; "example.com"; "example.org"; "example.net"; "example.invalid" ]

    /// A bare token is treated as a host only when its last dot-segment is a plausible top-level domain; this
    /// keeps identifiers such as `output_config.format` or `readme.md` out of the host class.
    let private topLevelDomains =
        set [ "com"; "org"; "net"; "invalid"; "io"; "dev"; "ai"; "sh"; "co"; "uk"; "de"; "fr"; "jp"; "cn"
              "test"; "example"; "local"; "internal" ]

    let private isLoopbackLiteral (host: string) =
        match IPAddress.TryParse host with
        | true, address -> IPAddress.IsLoopback address
        | _ -> false

    let private hostFindings (path: string) (pointer: string) (token: string) : Finding list =
        let findings = ResizeArray<Finding>()

        let scpCandidate =
            match token.IndexOf ':' with
            | -1 -> None
            | index -> Some("ssh://" + token.Substring(0, index) + "/" + token.Substring(index + 1))

        // A bare host, `host:port` and `host/path` are host-shaped too; a version number is not.
        let bareCandidate =
            if not (token.Contains('.', StringComparison.Ordinal))
               || not (token |> Seq.exists Char.IsAsciiLetter)
               || token.Contains('/', StringComparison.Ordinal)
               || token.Contains('\\', StringComparison.Ordinal) then
                None
            else
                let last = token.Split('.') |> Array.last
                let hostPart = last.Split(':').[0]

                if topLevelDomains.Contains(hostPart.ToLowerInvariant()) then
                    Some("http://" + token)
                else
                    None

        let candidates =
            [ yield token
              match scpCandidate with
              | Some value -> yield value
              | None -> ()
              match bareCandidate with
              | Some value -> yield value
              | None -> () ]

        let parsed =
            candidates
            |> List.tryPick (fun candidate ->
                match Uri.TryCreate(candidate, UriKind.Absolute) with
                | true, uri when uri.Host.Length > 0 -> Some uri
                | _ -> None)

        match parsed with
        | None -> ()
        | Some uri ->
            let host = uri.Host
            let allowed = allowedHosts.Contains host || isLoopbackLiteral host

            if not allowed then
                findings.Add(finding "corpus-guard.host" path pointer (sprintf "host %s is not on the allowlist" host))

            let userInfo = uri.UserInfo

            if userInfo <> "" && userInfo <> "user" && userInfo <> "git" then
                findings.Add(finding "corpus-guard.host" path pointer (sprintf "userinfo %s is not allowed" userInfo))

        List.ofSeq findings

    let private hasAlgorithm (header: string) : bool =
        try
            use document = JsonDocument.Parse header
            document.RootElement.TryGetProperty "alg" |> fst
        with _ ->
            false

    let private jwtFindings (path: string) (pointer: string) (token: string) : Finding list =
        let parts = token.Split('.')

        if parts.Length <> 3 then
            []
        else
            let decode (part: string) =
                let padded =
                    match part.Length % 4 with
                    | 0 -> part
                    | 2 -> part + "=="
                    | 3 -> part + "="
                    | _ -> part

                try
                    let bytes = Convert.FromBase64String(padded.Replace('-', '+').Replace('_', '/'))
                    Some(Encoding.UTF8.GetString bytes)
                with _ ->
                    None

            match decode parts.[0] with
            | Some header when (hasAlgorithm header) ->
                [ finding "corpus-guard.jwt" path pointer "a JWT header was found" ]
            | _ -> []

    let private contentFindings (corpus: string) : Finding list =
        let findings = ResizeArray<Finding>()
        let files = allCorpusFiles corpus

        /// Reads a leaf that was escaped once more: its characters are re-read as a JSON string body.
        let unescape (value: string) : string option =
            if not (value.Contains("\\", StringComparison.Ordinal)) then
                None
            else
                try
                    use document = JsonDocument.Parse("\"" + value + "\"")
                    document.RootElement.GetString() |> Option.ofObj
                with _ ->
                    None

        let rec walk (path: string) (prefix: string list) (node: Node) =
            match node with
            | Object properties ->
                for name, value in properties do
                    let pointer = pointer (prefix @ [ escapeSegment name ])

                    if
                        (String.Equals(name, "authorization", StringComparison.OrdinalIgnoreCase)
                         || String.Equals(name, "x-api-key", StringComparison.OrdinalIgnoreCase))
                        && (match value with
                            | String text -> text <> Redacted
                            | _ -> false)
                    then
                        findings.Add(finding "corpus-guard.auth-header" path pointer "an auth header carries a value other than REDACTED")

                    walk path (prefix @ [ escapeSegment name ]) value
            | Array items -> items |> List.iteri (fun index item -> walk path (prefix @ [ string index ]) item)
            | String value ->
                let pointer = pointer prefix

                // A manifest's `file`/`pointer` members are corpus paths, not data: they carry no token class.
                let manifestPathMember =
                    (path.EndsWith("corpus-manifest.json", StringComparison.Ordinal)
                     || path.EndsWith("capture-record.json", StringComparison.Ordinal))
                    && (pointer.EndsWith("/file", StringComparison.Ordinal)
                        || pointer.EndsWith("/pointer", StringComparison.Ordinal)
                        || pointer.EndsWith("/path", StringComparison.Ordinal))

                if
                    Environment.MachineName.Length > 2
                    && value.Contains(Environment.MachineName, StringComparison.Ordinal)
                then
                    findings.Add(finding "corpus-guard.machine-name" path pointer "a leaf carries the host machine name")

                for token in (if manifestPathMember then [] else tokens value) do
                    // An escaped leaf is checked both as written and after unescaping once.
                    let variants =
                        match unescape value with
                        | Some decoded when decoded <> value -> [ token; decoded ]
                        | _ -> [ token ]

                    for token in variants |> List.collect tokens |> List.distinct do
                        for part in token.Split([| '@'; ':' |], StringSplitOptions.RemoveEmptyEntries) do
                            // `$schema` is the structural JSON Schema identifier the tools declare, not a host
                            // the client contacts.
                            let hostClass =
                                if pointer.EndsWith("/$schema", StringComparison.Ordinal) then
                                    []
                                else
                                    hostFindings path pointer part

                            for item in hostClass @ jwtFindings path pointer part do
                                findings.Add item

                            match MailAddress.TryCreate token with
                            | true, address ->
                                if address.Address <> "user@example.invalid" then
                                    findings.Add(finding "corpus-guard.email" path pointer (sprintf "email %s is not user@example.invalid" address.Address))
                            | _ -> ()

                            if keyPrefixes |> List.exists (fun prefix -> part.StartsWith(prefix, StringComparison.Ordinal)) then
                                findings.Add(finding "corpus-guard.key-prefix" path pointer "a credential prefix was found")

                            let segments = part.Split([| '/'; '\\' |], StringSplitOptions.RemoveEmptyEntries) |> Array.toList

                            let homePath =
                                match segments with
                                | _ :: "Users" :: _ -> true
                                | "Users" :: _ :: _ -> true
                                | "home" :: user :: _ -> not (String.Equals(user, UserName, StringComparison.Ordinal))
                                | "root" :: _ -> true
                                | _ -> false

                            if homePath then
                                findings.Add(finding "corpus-guard.home-path" path pointer (sprintf "home path %s was found" part))

                            let isHex = part.Length >= 32 && part |> Seq.forall (fun character -> Uri.IsHexDigit character)
                            let isBase64 =
                                part.Length >= 32
                                && part |> Seq.forall (fun character ->
                                    Char.IsAsciiLetterOrDigit character || character = '+' || character = '/' || character = '=')

                            // The fixed 1x1 PNG is public: it is the redaction target and it is not a credential.
                            let pngExempt =
                                pointer.EndsWith("/source/data", StringComparison.Ordinal)
                                || value.StartsWith("data:image/", StringComparison.Ordinal)
                                || (pointer.EndsWith("/image/base64", StringComparison.Ordinal)
                                    && path.EndsWith("scratch-vocabulary.json", StringComparison.Ordinal))

                            // A committed digest is a sha256 of redacted bytes, not a credential.
                            let digestExempt =
                                (path.EndsWith("corpus-manifest.json", StringComparison.Ordinal)
                                 || path.EndsWith("capture-record.json", StringComparison.Ordinal))
                                && (pointer.EndsWith("/sha256", StringComparison.Ordinal)
                                    || pointer.EndsWith("/originalSha256", StringComparison.Ordinal)
                                    || pointer.EndsWith("/promptsSha256", StringComparison.Ordinal)
                                    || pointer.EndsWith("/integrity", StringComparison.Ordinal))

                            if (isHex || isBase64) && not (pngExempt || digestExempt) then
                                findings.Add(finding "corpus-guard.blob" path pointer (sprintf "a %d-character blob was found" part.Length))
            | _ -> ()

        for path in files do
            let absolute = Path.Combine(corpus, path.Replace('/', Path.DirectorySeparatorChar))

            match
                try
                    Some(parse (File.ReadAllBytes absolute))
                with _ ->
                    None
            with
            | None -> findings.Add(finding "corpus-guard.non-json" path "" "the file is not JSON")
            | Some node -> walk path [] node

        List.ofSeq findings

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
                        match properties |> List.tryFind (fun (property, _) -> property = "prose") with
                        | Some(_, Array entries) ->
                            entries
                            |> List.choose (fun entry ->
                                match entry with
                                | Object members ->
                                    let field name =
                                        members |> List.tryFind (fun (property, _) -> property = name)
                                        |> Option.bind (fun (_, value) ->
                                            match value with
                                            | String text -> Some text
                                            | _ -> None)

                                    let originalBytes =
                                        members |> List.tryFind (fun (property, _) -> property = "originalBytes")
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
                        match properties |> List.tryFind (fun (property, _) -> property = "words") with
                        | Some(_, Array words) ->
                            words
                            |> List.choose (fun word ->
                                match word with
                                | String value -> Some value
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
                        match properties |> List.tryFind (fun (property, _) -> property = "image") with
                        | Some(_, inner) ->
                            (match tryStringAt [ "base64" ] inner with
                             | Some value -> value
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
                findings.AddRange(manifestFindings corpus (parseElement document.RootElement))

            // Prose applies to recorded request bodies: an oracle or expected-body sidecar repeats the filler but
            // is derived from the same entries, so scanning it would double-count.
            findings.AddRange(
                proseFindings
                    corpus
                    rules
                    prose
                    (requestFiles (Path.Combine(corpus, "messages", "claude-code")) |> List.map (relative corpus))
            )
            findings.AddRange(contentFindings corpus)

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
