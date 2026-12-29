namespace Ghcp.Harness

module WorkflowGuard =

    open System
    open System.IO
    open System.Text.RegularExpressions

    type WorkflowFinding =
        { Rule: string
          Path: string
          Line: int
          Message: string }

    type private LineInfo =
        { Number: int
          Indent: int
          Trimmed: string
          Comment: string option }

    type private WorkflowFile =
        { Path: string
          Lines: LineInfo list }

    let private shaPattern = Regex(@"^[0-9a-f]{40}$", RegexOptions.Compiled)

    let private versionCommentPattern =
        Regex(@"^#\s*v\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.]+)?\s*$", RegexOptions.Compiled)

    let private telemetryVariables =
        [ "DOTNET_CLI_TELEMETRY_OPTOUT"
          "TESTINGPLATFORM_TELEMETRY_OPTOUT"
          "DOTNET_NOLOGO"
          "DOTNET_SKIP_FIRST_TIME_EXPERIENCE" ]

    [<Literal>]
    let private CiWorkflow = "ci.yml"

    /// The artifact names and capture run directories `ci.yml` may use: closed sets, because a failed-only rerun
    /// re-executes failed and skipped jobs only and GitHub deletes the previous attempt's artifacts, so a name
    /// that varies with `github.run_attempt` describes an artifact no rerun job can read. Adding an artifact or a
    /// capture suite means adding its value here in the same change.
    let private ciArtifactNames =
        set [ "self-test"; "ui"; "ui-e2e-main"; "build-${{ matrix.rid }}"; "build-linux-x64"
              "scan-host-${{ matrix.rid }}"; "ghcp-${{ matrix.rid }}"; "publish-${{ matrix.rid }}"
              "filtered-counts-${{ matrix.rid }}"; "test-captures-${{ matrix.rid }}"
              "test-egress-${{ matrix.rid }}-test"; "test-trx-${{ matrix.rid }}-test"
              "test-egress-${{ matrix.rid }}-aot"; "test-trx-${{ matrix.rid }}-aot"
              "smoke-${{ matrix.rid }}"; "smoke-captures-${{ matrix.rid }}"
              "test-egress-${{ github.job }}"; "test-trx-${{ github.job }}" ]
    let private ciCaptureRunNames =
        set [ "${{ github.run_id }}-${{ matrix.rid }}"; "${{ github.run_id }}-${{ matrix.rid }}-live"
              "${{ github.run_id }}-${{ matrix.rid }}-aot-live"
              "${{ github.run_id }}-egress-live" ]

    let private splitComment (line: string) : string * string option =
        let mutable inSingle = false
        let mutable inDouble = false
        let mutable escaped = false
        let mutable commentIndex = -1
        let mutable index = 0

        while commentIndex < 0 && index < line.Length do
            let character = line.[index]

            if escaped then
                escaped <- false
            elif character = '\\' && inDouble then
                escaped <- true
            elif character = '\'' && not inDouble then
                inSingle <- not inSingle
            elif character = '"' && not inSingle then
                inDouble <- not inDouble
            elif
                character = '#'
                && not inSingle
                && not inDouble
                && (index = 0 || Char.IsWhiteSpace line.[index - 1])
            then
                commentIndex <- index

            index <- index + 1

        if commentIndex >= 0 then
            line.Substring(0, commentIndex), Some(line.Substring commentIndex)
        else
            line, None

    let private makeLine (number: int) (raw: string) : LineInfo =
        let content, comment = splitComment raw
        let indent = content.Length - content.TrimStart(' ').Length

        { Number = number
          Indent = indent
          Trimmed = content.Trim()
          Comment = comment }

    let private unquote (value: string) : string =
        let trimmed = value.Trim()

        if
            trimmed.Length >= 2
            && ((trimmed.StartsWith("\"", StringComparison.Ordinal)
                 && trimmed.EndsWith("\"", StringComparison.Ordinal))
                || (trimmed.StartsWith("'", StringComparison.Ordinal)
                    && trimmed.EndsWith("'", StringComparison.Ordinal)))
        then
            trimmed.Substring(1, trimmed.Length - 2)
        else
            trimmed

    /// `key: value` with the key unquoted, so `"uses": actions/checkout@v4` cannot hide an unpinned action.
    let private tryKeyValue (text: string) : (string * string) option =
        match text.IndexOf(':') with
        | -1 -> None
        | index ->
            let key = unquote (text.Substring(0, index).Trim())
            let value = text.Substring(index + 1).Trim()

            if key.Length = 0 then None else Some(key, value)

    let private listItemContent (trimmed: string) : string =
        if trimmed.StartsWith("- ", StringComparison.Ordinal) then
            trimmed.Substring(2).Trim()
        else
            trimmed

    let private blockAfter (lines: LineInfo list) (header: LineInfo) : LineInfo list =
        lines
        |> List.skipWhile (fun line -> line.Number <= header.Number)
        |> List.takeWhile (fun line -> line.Trimmed.Length = 0 || line.Indent > header.Indent)

    let private topLevelKey (lines: LineInfo list) (key: string) : LineInfo option =
        lines
        |> List.tryFind (fun line ->
            line.Indent = 0
            && (match tryKeyValue line.Trimmed with
                | Some(candidate, _) -> candidate = key
                | None -> false))

    let private readWorkflow (root: string) (fullPath: string) : WorkflowFile =
        let relativePath = Path.GetRelativePath(root, fullPath).Replace('\\', '/')

        let lines =
            File.ReadAllLines fullPath
            |> Array.mapi (fun index raw -> makeLine (index + 1) raw)
            |> Array.toList

        { Path = relativePath
          Lines = lines }

    let private usesValue (line: LineInfo) : string option =
        match tryKeyValue (listItemContent line.Trimmed) with
        | Some(key, value) when key = "uses" -> Some(unquote value)
        | _ -> None

    let private splitAction (value: string) : string * string =
        match value.LastIndexOf '@' with
        | -1 -> value, ""
        | index -> value.Substring(0, index), value.Substring(index + 1)

    let private stepWindow (lines: LineInfo list) (usesLine: LineInfo) : LineInfo list =
        lines
        |> List.skipWhile (fun line -> line.Number <= usesLine.Number)
        |> List.takeWhile (fun line -> line.Trimmed.Length = 0 || line.Indent > usesLine.Indent)

    let private windowEntries (window: LineInfo list) : (string * string) list =
        window
        |> List.choose (fun line ->
            if line.Trimmed.Length = 0 then
                None
            else
                tryKeyValue (listItemContent line.Trimmed))

    /// Entries of a one-line flow mapping: `env: { A: 1, B: 2 }` -> [ ("A", "1"); ("B", "2") ].
    let private flowEntries (text: string) : (string * string) list =
        match text.IndexOf('{'), text.IndexOf('}') with
        | openIndex, closeIndex when openIndex >= 0 && closeIndex > openIndex ->
            text
                .Substring(openIndex + 1, closeIndex - openIndex - 1)
                .Split(',')
            |> Array.choose (fun entry -> tryKeyValue (listItemContent (entry.Trim())))
            |> Array.toList
        | _ -> []

    /// `key:` with nothing after the colon opens a mapping block.
    let private isMappingHeader (line: LineInfo) : bool =
        match tryKeyValue (listItemContent line.Trimmed) with
        | Some(_, value) -> value.Length = 0
        | None -> false

    let private workflowFiles (root: string) : string list =
        let directory = Path.Combine(root, ".github", "workflows")

        if not (Directory.Exists directory) then
            []
        else
            Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
            |> Seq.filter (fun path ->
                let extension = Path.GetExtension path
                extension.Equals(".yml", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase))
            |> Seq.map Path.GetFullPath
            |> Seq.sort
            |> Seq.toList

    let scan (root: string) : WorkflowFinding list =
        let findings = ResizeArray<WorkflowFinding>()

        let add rule (relativePath: string) line message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  Line = line
                  Message = message }

        let pinPath = Path.Combine(root, ".harness", "dotnet10-sdk.txt")

        let pin =
            if File.Exists pinPath then
                File.ReadAllLines pinPath
                |> Array.map (fun line -> line.Trim())
                |> Array.tryFind (fun line -> line.Length > 0)
            else
                None

        match pin with
        | None ->
            add "WF.sdk-pin-missing" ".harness/dotnet10-sdk.txt" 0 "the exact .NET 10 SDK version pin is missing or empty"
        | Some _ -> ()

        let files = workflowFiles root

        if files.IsEmpty then
            add "WF.workflows-missing" ".github/workflows" 0 "no workflow directory"

        for fullPath in files do
            let workflow = readWorkflow root fullPath
            let path = workflow.Path
            let lines = workflow.Lines
            let fileName = Path.GetFileName path

            for line in lines do
                match usesValue line with
                | Some value when not (value.StartsWith("./", StringComparison.Ordinal)) ->
                    let action, reference = splitAction value

                    if action.Length = 0 || not (shaPattern.IsMatch reference) then
                        add
                            "WF.action-unpinned"
                            path
                            line.Number
                            (sprintf "%s is not pinned to a 40-character lowercase commit SHA" value)
                    else
                        match line.Comment with
                        | Some comment when versionCommentPattern.IsMatch(comment.Trim()) -> ()
                        | _ ->
                            add
                                "WF.action-unpinned"
                                path
                                line.Number
                                (sprintf "%s is pinned without a '# vX.Y.Z' comment" value)
                | _ -> ()

            // `permissions: write-all` grants every scope; the design wants an explicit `contents: read`.
            let allowedWriteScopes =
                if fileName.Equals("release.yml", StringComparison.Ordinal) then
                    [ "contents" ]
                else
                    []

            /// Block form and `{ scope: access }` flow form; `None` for a scalar `write-all`/`read-all`.
            let permissionEntries (header: LineInfo) : (string * string) list option =
                match tryKeyValue header.Trimmed with
                | Some(_, value) when value.Length > 0 ->
                    if value.TrimStart().StartsWith("{", StringComparison.Ordinal) then
                        Some(flowEntries value)
                    else
                        None
                | _ -> Some(blockAfter lines header |> windowEntries)

            let addExcessWrites (level: string) (line: LineInfo) (skip: string list) =
                for key, raw in permissionEntries line |> Option.defaultValue [] do
                    let granted = unquote raw

                    if not (List.contains key skip) && granted = "write" && not (List.contains key allowedWriteScopes) then
                        add "WF.permissions-missing" path line.Number (sprintf "%s grants %s: write" level key)

            match topLevelKey lines "permissions" with
            | None -> add "WF.permissions-missing" path 1 "no top-level permissions: block"
            | Some header ->
                match permissionEntries header with
                | None ->
                    match tryKeyValue header.Trimmed with
                    | Some(_, value) ->
                        add
                            "WF.permissions-missing"
                            path
                            header.Number
                            (sprintf "permissions must be a block that grants contents: read (found '%s')" (unquote value))
                    | None -> ()
                | Some entries ->
                    match entries |> List.tryFind (fun (key, _) -> key = "contents") with
                    | None ->
                        add "WF.permissions-missing" path header.Number "permissions does not grant contents: read"
                    | Some(_, granted) ->
                        let granted = unquote granted

                        let allowed = granted = "read" || (granted = "write" && List.contains "contents" allowedWriteScopes)

                        if not allowed then
                            add
                                "WF.permissions-missing"
                                path
                                header.Number
                                (sprintf "permissions grants contents: %s" granted)

                    addExcessWrites "top-level permissions" header [ "contents" ]

            match topLevelKey lines "env" with
            | None -> add "WF.telemetry-env" path 1 "no workflow-level env: block"
            | Some envHeader ->
                let entries = blockAfter lines envHeader |> windowEntries

                let missing =
                    telemetryVariables
                    |> List.filter (fun key ->
                        entries
                        |> List.exists (fun (entryKey, entryValue) -> entryKey = key && unquote entryValue = "1")
                        |> not)

                if not missing.IsEmpty then
                    add
                        "WF.telemetry-env"
                        path
                        envHeader.Number
                        (sprintf "workflow env does not set 1 for %s" (String.Join(", ", missing)))

            // A job- or step-level env: can override the workflow default; telemetry stays on only at 1.
            let reportOverride (line: LineInfo) (key: string) (value: string) =
                let value = unquote value

                if value <> "1" then
                    add
                        "WF.telemetry-env"
                        path
                        line.Number
                        (sprintf "%s is %s at this level; it must be 1 wherever it is set" key value)

            for line in lines do
                let content = listItemContent line.Trimmed

                match tryKeyValue content with
                | Some(key, value) when (telemetryVariables |> List.contains key) -> reportOverride line key value
                | _ -> ()

                // `env: { DOTNET_NOLOGO: 0 }` carries the override in a flow mapping the block scan cannot see.
                for key, value in flowEntries content do
                    if telemetryVariables |> List.contains key then
                        reportOverride line key value

            let jobs =
                topLevelKey lines "jobs"
                |> Option.map (fun header ->
                    let section = blockAfter lines header
                    let nonBlank = section |> List.filter (fun line -> line.Trimmed.Length > 0)
                    let jobIndent = if nonBlank.IsEmpty then 0 else nonBlank.Head.Indent

                    let headers =
                        nonBlank
                        |> List.filter (fun line -> line.Indent = jobIndent && isMappingHeader line)

                    header, section, headers)

            // A job-level `permissions:` replaces the workflow grant for that job, so a write scope the
            // workflow does not allowlist is a widened token even though the top-level block is narrow.
            match jobs with
            | None -> ()
            | Some(_, section, headers) ->
                for jobHeader in headers do
                    let body =
                        blockAfter section jobHeader |> List.filter (fun line -> line.Trimmed.Length > 0)

                    match body with
                    | [] -> ()
                    | first :: _ ->
                        body
                        |> List.filter (fun line ->
                            line.Indent = first.Indent
                            && (match tryKeyValue line.Trimmed with
                                | Some(key, _) -> key = "permissions"
                                | None -> false))
                        |> List.iter (fun line ->
                            match permissionEntries line with
                            | None ->
                                match tryKeyValue line.Trimmed with
                                | Some(_, value) when unquote value <> "read-all" ->
                                    add
                                        "WF.permissions-missing"
                                        path
                                        line.Number
                                        (sprintf
                                            "job-level permissions is '%s'; grant only the scopes the job needs"
                                            (unquote value))
                                | _ -> ()
                            | Some _ -> addExcessWrites "job-level permissions" line [])

            // Only ci.yml owns the tier-1 publish matrix; bench.yml/release.yml have their own jobs.
            if fileName.Equals(CiWorkflow, StringComparison.Ordinal) then
                match jobs with
                | None -> add "WF.tier1-rids" path 1 "no jobs: section"
                | Some(jobsHeader, jobsSection, jobHeaders) ->
                    match jobHeaders |> List.tryFind (fun line ->
                        match tryKeyValue line.Trimmed with
                        | Some(key, _) -> key = "tier1"
                        | None -> false) with
                    | None -> add "WF.tier1-rids" path jobsHeader.Number "no tier1 job"
                    | Some tier1Header ->
                        let body = blockAfter jobsSection tier1Header

                        let rids =
                            match body |> List.tryFind (fun line -> line.Trimmed = "strategy:") with
                            | None -> []
                            | Some strategyHeader ->
                                match
                                    blockAfter body strategyHeader
                                    |> List.tryFind (fun line -> line.Trimmed = "matrix:")
                                with
                                | None -> []
                                | Some matrixHeader ->
                                    match
                                        blockAfter body matrixHeader
                                        |> List.tryFind (fun line -> line.Trimmed = "include:")
                                    with
                                    | None -> []
                                    | Some includeHeader ->
                                        blockAfter body includeHeader
                                        |> List.choose (fun line ->
                                            match tryKeyValue (listItemContent line.Trimmed) with
                                            | Some(key, value) when key = "rid" -> Some(unquote value)
                                            | _ -> None)

                        let required = [ "linux-x64"; "win-x64" ]
                        let withMacOs = [ "linux-x64"; "osx-arm64"; "win-x64" ]
                        let actual = List.sort rids

                        if actual <> required && actual <> withMacOs then
                            add
                                "WF.tier1-rids"
                                path
                                tier1Header.Number
                                (sprintf "tier1 matrix rids are [%s]" (String.Join(", ", rids)))

                // The offline job is the OS-level backstop: a namespace with only `lo`, run as the runner
                // user, with the canary in denied mode. Missing pieces make it silently weaker.
                match jobs with
                | None -> ()
                | Some(_, jobsSection, jobHeaders) ->
                    let egressJobIds = [ "egress-deny"; "egress-deny-tests" ]
                    let egressHeaders =
                        jobHeaders
                        |> List.filter (fun line ->
                            match tryKeyValue line.Trimmed with
                            | Some(key, _) -> List.contains key egressJobIds
                            | None -> false)
                    let bodyTextOf header =
                        blockAfter jobsSection header
                        |> List.map (fun line -> line.Trimmed)
                        |> String.concat "\n"
                    let hasUnshare header =
                        blockAfter jobsSection header
                        |> List.map (fun line -> line.Trimmed)
                        |> List.contains "sudo unshare --net -- sh -c '"
                    let egressHeader =
                        egressHeaders
                        |> List.tryFind hasUnshare
                        |> Option.orElseWith (fun () -> List.tryHead egressHeaders)
                    match egressHeader with
                    | None -> add "WF.egress-deny-job" path 1 "no egress-deny job"
                    | Some jobHeader ->
                        let body = blockAfter jobsSection jobHeader
                        let bodyText = bodyTextOf jobHeader
                        let runsOn =
                            body
                            |> List.tryPick (fun line ->
                                match tryKeyValue line.Trimmed with
                                | Some(key, value) when key = "runs-on" -> Some(unquote value)
                                | _ -> None)

                        if runsOn <> Some "ubuntu-24.04" then
                            add
                                "WF.egress-deny-job"
                                path
                                jobHeader.Number
                                (sprintf "egress-deny runs-on %s; the namespace depends on ubuntu-24.04" (defaultArg runsOn "nothing"))

                        if
                            body
                            |> List.exists (fun line ->
                                line.Trimmed.StartsWith("continue-on-error:", StringComparison.Ordinal))
                        then
                            add "WF.egress-deny-job" path jobHeader.Number "egress-deny must not be continue-on-error"

                        for token in
                            [ "unshare --net"
                              "setpriv --reuid"
                              "GHCP_TEST_EGRESS_EXPECT_DENIED=1"
                              "build.fsx gate --group tests" ] do
                            if not (bodyText.Contains(token, StringComparison.Ordinal)) then
                                add "WF.egress-deny-job" path jobHeader.Number (sprintf "egress-deny does not run %s" token)

                // The evidence guard needs full history and the per-event evidence base (Goal 0002c).
                match jobs with
                | None -> ()
                | Some(_, jobsSection, jobHeaders) ->
                    match
                        jobHeaders
                        |> List.tryFind (fun line ->
                            match tryKeyValue line.Trimmed with
                            | Some(key, _) -> key = "guards"
                            | None -> false)
                    with
                    | None -> add "WF.guards-full-history" path 1 "no guards job"
                    | Some guardsHeader ->
                        let body = blockAfter jobsSection guardsHeader

                        let checkouts =
                            body
                            |> List.filter (fun line ->
                                match usesValue line with
                                | Some value -> fst (splitAction value) = "actions/checkout"
                                | None -> false)

                        let fullHistory =
                            checkouts
                            |> List.exists (fun line ->
                                stepWindow body line
                                |> windowEntries
                                |> List.exists (fun (key, value) -> key = "fetch-depth" && unquote value = "0"))

                        if not fullHistory then
                            add "WF.guards-full-history" path guardsHeader.Number "guards job checkout must set fetch-depth: 0"

                        let setsPullRequestBase =
                            body
                            |> List.exists (fun line ->
                                line.Trimmed.Contains("GHCP_EVIDENCE_BASE", StringComparison.Ordinal)
                                && line.Trimmed.Contains("github.event.pull_request.base.sha", StringComparison.Ordinal))

                        if not setsPullRequestBase then
                            add
                                "WF.guards-full-history"
                                path
                                guardsHeader.Number
                                "guards job must set GHCP_EVIDENCE_BASE from github.event.pull_request.base.sha"

                        let resolvesBase =
                            body
                            |> List.tryFind (fun line -> tryKeyValue line.Trimmed = Some("steps", ""))
                            |> Option.exists (fun steps ->
                                let stepLines =
                                    body
                                    |> List.skipWhile (fun line -> line.Number <= steps.Number)
                                    |> List.takeWhile (fun line ->
                                        line.Trimmed = "" || line.Indent > steps.Indent
                                        || (line.Indent = steps.Indent && line.Trimmed.StartsWith("- ", StringComparison.Ordinal)))
                                let itemIndent =
                                    stepLines |> List.tryFind (fun line -> line.Trimmed.StartsWith("- ", StringComparison.Ordinal))
                                    |> Option.map (fun line -> line.Indent)
                                stepLines
                                |> List.filter (fun line ->
                                    Some line.Indent = itemIndent && line.Trimmed.StartsWith("- ", StringComparison.Ordinal))
                                |> List.exists (fun item ->
                                    let window = stepWindow stepLines item
                                    let first = { item with Indent = item.Indent + 2; Trimmed = listItemContent item.Trimmed }
                                    first :: window
                                    |> List.exists (fun line ->
                                        match tryKeyValue line.Trimmed with
                                        | Some("run", value) when line.Indent = first.Indent ->
                                            let script =
                                                if value.StartsWith("|", StringComparison.Ordinal) || value.StartsWith(">", StringComparison.Ordinal) then
                                                    blockAfter window line |> List.map (fun source -> source.Trimmed) |> String.concat "\n"
                                                else value
                                            [ "GHCP_EVIDENCE_BASE"; "GITHUB_ENV"; "origin/main"; "HEAD" ]
                                            |> List.forall (fun token -> script.Contains(token, StringComparison.Ordinal))
                                            |> fun hasTokens -> hasTokens && not (script.Contains("${{", StringComparison.Ordinal))
                                        | _ -> false)))

                        if not resolvesBase then
                            add
                                "WF.guards-full-history"
                                path
                                guardsHeader.Number
                                "guards job needs a run step resolving HEAD or origin/main into GITHUB_ENV"

                // Artifacts and caches are the only cross-job handoff in CI, and a failed-only rerun
                // re-runs failed and skipped jobs only. GitHub deletes the previous attempt's
                // artifacts, so a consumer re-derives a missing download; a cache survives an attempt
                // and carries the provenance-bound reports that only their designated job may write.
                match jobs with
                | None -> ()
                | Some(_, jobsSection, jobHeaders) ->
                    let stepItems (body: LineInfo list) : LineInfo list =
                        match body |> List.tryFind (fun line -> tryKeyValue line.Trimmed = Some("steps", "")) with
                        | None -> []
                        | Some header ->
                            let steps = blockAfter body header
                            let isItem (line: LineInfo) =
                                listItemContent line.Trimmed <> line.Trimmed

                            match steps |> List.tryFind isItem with
                            | None -> []
                            | Some first ->
                                steps |> List.filter (fun line -> line.Indent = first.Indent && isItem line)

                    let entriesOf (body: LineInfo list) (item: LineInfo) : (string * string) list =
                        let first = { item with Indent = item.Indent + 2; Trimmed = listItemContent item.Trimmed }
                        (first :: stepWindow body item) |> windowEntries

                    let withEntriesOf (body: LineInfo list) (item: LineInfo) : (string * string) list =
                        let window = stepWindow body item
                        match window |> List.tryFind (fun line -> line.Trimmed = "with:") with
                        | None -> []
                        | Some header -> blockAfter window header |> windowEntries

                    let entry key (entries: (string * string) list) : string option =
                        entries |> List.tryPick (fun (name, value) -> if name = key then Some(unquote value) else None)

                    let reportArtifactName (item: LineInfo) (name: string) =
                        if not (Set.contains name ciArtifactNames) then
                            add
                                "WF.artifact-rerun"
                                path
                                item.Number
                                (sprintf
                                    "artifact name %s is not registered as attempt-stable; a failed-only rerun reads the name the skipped producer uploaded"
                                    name)

                    for jobHeader in jobHeaders do
                        let body = blockAfter jobsSection jobHeader

                        for item in stepItems body do
                            let entries = entriesOf body item

                            match entry "uses" entries with
                            | Some stepUse ->
                                match splitAction stepUse with
                                | ("actions/upload-artifact", _)
                                | ("actions/download-artifact", _) ->
                                    match entry "name" (withEntriesOf body item) with
                                    | Some name -> reportArtifactName item name
                                    | None -> ()
                                | _ -> ()
                            | None -> ()

                // The capture run directory name merges the producing jobs' captures with the guard
                // job, so it must name the same directory on a failed-only rerun.
                for line in lines do
                    match tryKeyValue (listItemContent line.Trimmed) with
                    | Some("GHCP_MOCK_CAPTURE_RUN", value) ->
                        let name = unquote value
                        if not (Set.contains name ciCaptureRunNames) then
                            add
                                "WF.capture-run"
                                path
                                line.Number
                                (sprintf
                                    "capture run directory %s is not registered as attempt-stable; the capture guard job reads the same directory on a failed-only rerun"
                                    name)
                    | _ -> ()

            match pin with
            | None -> ()
            | Some pinnedVersion ->
                for line in lines do
                    match usesValue line with
                    | Some value ->
                        let action, _ = splitAction value

                        if action = "actions/setup-dotnet" then
                            let entries = stepWindow lines line |> windowEntries

                            let globalJson =
                                entries
                                |> List.tryPick (fun (key, entryValue) ->
                                    if key = "global-json-file" then Some(unquote entryValue) else None)

                            let dotnetVersion =
                                entries
                                |> List.tryPick (fun (key, entryValue) ->
                                    if key = "dotnet-version" then Some(unquote entryValue) else None)

                            let missing =
                                [ if globalJson <> Some "global.json" then
                                      "global-json-file: global.json"
                                  if dotnetVersion <> Some pinnedVersion then
                                      sprintf "dotnet-version: %s" pinnedVersion ]

                            if not missing.IsEmpty then
                                add
                                    "WF.setup-dotnet-pin"
                                    path
                                    line.Number
                                    (sprintf "setup-dotnet is missing %s" (String.Join(" and ", missing)))
                    | None -> ()

        findings
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList
