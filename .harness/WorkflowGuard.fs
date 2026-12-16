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

    let private jobKeyPattern = Regex(@"^[A-Za-z0-9_.-]+:\s*$", RegexOptions.Compiled)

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

    let private tryKeyValue (text: string) : (string * string) option =
        match text.IndexOf(':') with
        | -1 -> None
        | index ->
            let key = text.Substring(0, index).Trim()
            let value = text.Substring(index + 1).Trim()

            if key.Length = 0 then None else Some(key, value)

    let private listItemContent (trimmed: string) : string =
        if trimmed.StartsWith("- ", StringComparison.Ordinal) then
            trimmed.Substring(2).Trim()
        else
            trimmed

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

    let private blockAfter (lines: LineInfo list) (header: LineInfo) : LineInfo list =
        lines
        |> List.skipWhile (fun line -> line.Number <= header.Number)
        |> List.takeWhile (fun line -> line.Trimmed.Length = 0 || line.Indent > header.Indent)

    let private topLevelKey (lines: LineInfo list) (key: string) : LineInfo option =
        lines
        |> List.tryFind (fun line ->
            line.Indent = 0 && line.Trimmed.StartsWith(key + ":", StringComparison.Ordinal))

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

    let scan (root: string) : WorkflowFinding list =
        let findings = ResizeArray<WorkflowFinding>()

        let add rule (relativePath: string) line message =
            findings.Add
                { Rule = rule
                  Path = relativePath
                  Line = line
                  Message = message }

        let workflowsDirectory = Path.Combine(root, ".github", "workflows")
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

        if not (Directory.Exists workflowsDirectory) then
            add "WF.workflows-missing" ".github/workflows" 0 "no workflow directory"
        else
            let workflows =
                Directory.EnumerateFiles(workflowsDirectory, "*.yml", SearchOption.TopDirectoryOnly)
                |> Seq.map Path.GetFullPath
                |> Seq.sort
                |> Seq.map (readWorkflow root)
                |> Seq.toList

            for workflow in workflows do
                let path = workflow.Path
                let lines = workflow.Lines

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

                if (topLevelKey lines "permissions").IsNone then
                    add "WF.permissions-missing" path 1 "no top-level permissions: block"

                match topLevelKey lines "env" with
                | None -> add "WF.telemetry-env" path 1 "no workflow-level env: block"
                | Some envHeader ->
                    let entries = blockAfter lines envHeader |> windowEntries

                    let required =
                        [ "DOTNET_CLI_TELEMETRY_OPTOUT"
                          "DOTNET_NOLOGO"
                          "DOTNET_SKIP_FIRST_TIME_EXPERIENCE" ]

                    let missing =
                        required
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

                match topLevelKey lines "jobs" with
                | None -> add "WF.tier1-rids" path 1 "no jobs: section"
                | Some jobsHeader ->
                    let jobsSection = blockAfter lines jobsHeader
                    let nonBlank = jobsSection |> List.filter (fun line -> line.Trimmed.Length > 0)
                    let jobIndent = if nonBlank.IsEmpty then 0 else nonBlank.Head.Indent

                    let jobHeaders =
                        nonBlank
                        |> List.filter (fun line -> line.Indent = jobIndent && jobKeyPattern.IsMatch line.Trimmed)

                    match jobHeaders |> List.tryFind (fun line -> line.Trimmed = "tier1:") with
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

                        let expected = [ "win-x64"; "linux-x64"; "osx-arm64" ]

                        if List.sort rids <> List.sort expected then
                            add
                                "WF.tier1-rids"
                                path
                                tier1Header.Number
                                (sprintf "tier1 matrix rids are [%s]" (String.Join(", ", rids)))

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
