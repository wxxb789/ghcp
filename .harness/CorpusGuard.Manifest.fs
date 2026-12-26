namespace Ghcp.Harness

/// `corpus-guard` check 1: the provenance manifest, parsed with STJ.
module CorpusGuardManifest =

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

    // ------------------------------------------------------------- manifest

    let findings (corpus: string) (manifest: Node) : Finding list =
        let findings = ResizeArray<Finding>()
        let add field message = findings.Add(finding ("corpus-guard.manifest." + field) "corpus-manifest.json" field message)

        let text (segments: string list) =
            match tryStringAt segments manifest with
            | Some value -> value.Raw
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
                    |> List.tryFind (fun (property, _) -> property.Raw = "scratchDeleted")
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

        let ridStartsLinux =
            match tryStringAt [ "rid" ] manifest with
            | Some rid -> ParsedText.startsWith (rid.Text, RuleTable.linuxPrefix)
            | None -> false

        if not ridStartsLinux then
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
                    | Some value -> value.Raw :: collect (index + 1)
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
            match properties |> List.tryFind (fun (property, _) -> property.Raw = "ignoredRequests") with
            | Some(_, Array entries) ->
                for entry in entries do
                    let entryMethod =
                        match entry with
                        | Object members ->
                            members |> List.tryFind (fun (property, _) -> property.Raw = "method")
                            |> Option.bind (fun (_, value) ->
                                match value with
                                | String text -> Some text.Raw
                                | _ -> None)
                        | _ -> None

                    let entryPath =
                        match entry with
                        | Object members ->
                            members |> List.tryFind (fun (property, _) -> property.Raw = "path")
                            |> Option.bind (fun (_, value) ->
                                match value with
                                | String text -> Some text.Raw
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
                            |> List.tryFind (fun (property, _) -> property.Raw = "count")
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
                                        property.Raw = "method"
                                        && (match value with
                                            | String text -> String.Equals(text.Raw, method, StringComparison.Ordinal)
                                            | _ -> false))
                                | _ -> false)
                            |> List.length

                        if occurrences > 1 then
                            add "ignoredRequests" (sprintf "ignoredRequests lists %s more than once" method)
                    | None -> ()
            | _ -> add "ignoredRequests" "ignoredRequests is not an array"

            let promptsSha =
                match properties |> List.tryFind (fun (property, _) -> property.Raw = "promptsSha256") with
                | Some(_, String value) -> Some value.Raw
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
                match properties |> List.tryFind (fun (property, _) -> property.Raw = "files") with
                | Some(_, Array entries) ->
                    entries
                    |> List.choose (fun entry ->
                        match entry with
                        | Object members ->
                            let file =
                                members |> List.tryFind (fun (property, _) -> property.Raw = "path")
                                |> Option.bind (fun (_, value) ->
                                    match value with
                                    | String text -> Some text.Raw
                                    | _ -> None)

                            let digest =
                                members |> List.tryFind (fun (property, _) -> property.Raw = "sha256")
                                |> Option.bind (fun (_, value) ->
                                    match value with
                                    | String text -> Some text.Raw
                                    | _ -> None)

                            match file, digest with
                            | Some path, Some hash -> Some(path, hash)
                            | _ -> None
                        | _ -> None)
                | _ -> []
            | _ -> []

        // Request files only: a `.meta.`/`.oracle.`/`.out.` sidecar is not a recorded request, exactly as
        // `realUnique` already excludes it. Both corpora are checked; a zero count_tokens folder still has to be
        // the folder the manifest names.
        let claudeCode =
            requestFiles (Path.Combine(corpus, "messages", "claude-code"))
            @ requestFiles (Path.Combine(corpus, "count_tokens", "claude-code"))
            |> List.map (relative corpus)

        let listedPaths = listed |> List.map fst

        for path in claudeCode do
            if not (List.contains path listedPaths) then
                add "files" (sprintf "%s is not listed in files" path)

        if List.length listedPaths <> List.length (List.distinct listedPaths) then
            add "files" "files lists a path more than once"

        for path, digest in listed do
            let absolute = Path.Combine(corpus, path)

            if not (File.Exists absolute) then
                add "files" (sprintf "files names missing path %s" path)
            elif sha256 (File.ReadAllBytes absolute) <> digest then
                add "files" (sprintf "the sha256 of %s does not match the manifest" path)

        // counts equal the per-folder request-file counts (sidecars are never counted)
        match manifest with
        | Object properties ->
            match properties |> List.tryFind (fun (property, _) -> property.Raw = "counts") with
            | Some(_, Object counts) ->
                // An empty object proves nothing: both corpora the capture driver writes must be named.
                let names = counts |> List.map (fun (folder, _) -> folder.Raw)

                for required in [ "messages/claude-code"; "count_tokens/claude-code" ] do
                    if not (List.contains required names) then
                        add "counts" (sprintf "counts has no %s entry" required)

                for folder, value in counts do
                    let actual = requestFiles (Path.Combine(corpus, folder.Raw)) |> List.length

                    let expected =
                        match value with
                        | Number raw ->
                            match Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture) with
                            | true, parsed -> parsed
                            | _ -> -1
                        | _ -> -1

                    if actual <> expected then
                        add "counts" (sprintf "counts.%s is %d but %d request files are committed" folder.Raw expected actual)
            | _ -> add "counts" "counts is not an object"
        | _ -> ()

        // ignoredRequests is the run's own counter file: it must equal the `ignored` array of the committed
        // `ignored.json` the capture record lists.
        let ignoredFile = Path.Combine(corpus, "ignored.json")

        if not (File.Exists ignoredFile) then
            add "ignoredRequests" "ignored.json is missing from the corpus"
        else
            let recorded =
                try
                    let node = parse (File.ReadAllBytes ignoredFile)

                    match node with
                    | Object properties ->
                        match properties |> List.tryFind (fun (property, _) -> property.Raw = "ignored") with
                        | Some(_, Array entries) ->
                            entries
                            |> List.choose (fun entry ->
                                match entry with
                                | Object members ->
                                    let field name =
                                        members
                                        |> List.tryFind (fun (property, _) -> property.Raw = name)
                                        |> Option.bind (fun (_, value) ->
                                            match value with
                                            | String text -> Some text.Raw
                                            | Number raw -> Some raw
                                            | _ -> None)

                                    match field "method", field "path", field "count" with
                                    | Some method, Some path, Some count -> Some(method, path, count)
                                    | _ -> None
                                | _ -> None)
                        | Some _ ->
                            add "ignoredRequests" "ignored.json ignored is not an array"
                            []
                        | None ->
                            add "ignoredRequests" "ignored.json has no ignored array"
                            []
                    | _ ->
                        add "ignoredRequests" "ignored.json is not an object"
                        []
                with error ->
                    add "ignoredRequests" (sprintf "ignored.json cannot be parsed: %s" error.Message)
                    []

            let listed =
                match manifest with
                | Object properties ->
                    match properties |> List.tryFind (fun (property, _) -> property.Raw = "ignoredRequests") with
                    | Some(_, Array entries) ->
                        entries
                        |> List.choose (fun entry ->
                            match entry with
                            | Object members ->
                                let field name =
                                    members
                                    |> List.tryFind (fun (property, _) -> property.Raw = name)
                                    |> Option.bind (fun (_, value) ->
                                        match value with
                                        | String text -> Some text.Raw
                                        | Number raw -> Some raw
                                        | _ -> None)

                                match field "method", field "path", field "count" with
                                | Some method, Some path, Some count -> Some(method, path, count)
                                | _ -> None
                            | _ -> None)
                    | _ -> []
                | _ -> []

            if List.sort recorded <> List.sort listed then
                add "ignoredRequests" "ignoredRequests does not equal the ignored array of ignored.json"

        // prose is non-empty when a claude-code file carries system or tools
        let carriesProse =
            claudeCode
            |> List.exists (fun path ->
                let node =
                    try
                        Some(parse (File.ReadAllBytes(Path.Combine(corpus, path))))
                    with _ ->
                        None

                match node with
                | Some(Object properties) ->
                    properties
                    |> List.exists (fun (property, value) ->
                        match property.Raw, value with
                        | "system", Null -> false
                        | "system", _ -> true
                        | "tools", Array [] -> false
                        | "tools", _ -> true
                        | _ -> false)
                | _ -> false)

        let proseCount =
            match manifest with
            | Object properties ->
                match properties |> List.tryFind (fun (property, _) -> property.Raw = "prose") with
                | Some(_, Array entries) -> List.length entries
                | _ -> 0
            | _ -> 0

        if carriesProse && proseCount = 0 then
            add "prose" "prose is empty although a claude-code file carries system or tools"

        List.ofSeq findings
