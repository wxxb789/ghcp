namespace Ghcp.Harness

module EvidenceLog =

    open System
    open System.IO
    open System.Text
    open System.Text.RegularExpressions
    let ord = StringComparison.Ordinal
    let startsWith (prefix: string) (value: string) = value.StartsWith(prefix, ord)
    let private endsWith (suffix: string) (value: string) = value.EndsWith(suffix, ord)
    let regex (pattern: string) (value: string) = Regex.IsMatch(value, pattern)
    type EvidenceFinding = { Rule: string; Path: string; Line: int; Message: string }

    let finding rule path line message : EvidenceFinding =
        { Rule = rule; Path = path; Line = line; Message = message }

    let splitLines (text: string) : string[] =
        if text.Length = 0 then [||]
        else
            let parts = text.Split('\n')
            if parts.Length > 0 && parts.[parts.Length - 1] = "" then Array.sub parts 0 (parts.Length - 1) else parts

    let private decodeUtf8 (bytes: byte[]) : Result<string, string> =
        try Ok((UTF8Encoding(false, true)).GetString bytes) with ex -> Error ex.Message
    let stripTicks (text: string) : string =
        let trimmed = text.Trim()
        if trimmed.Length >= 2 && trimmed.StartsWith("`", ord) && trimmed.EndsWith("`", ord) then
            trimmed.Substring(1, trimmed.Length - 2).Trim()
        else trimmed
    // ---- Log parsing ----
    type LogKind = Red | Green
    type ParsedLog =
        { RelativePath: string; Bytes: byte[]; Lines: string[]
          Commit: string option; Command: string option; Spec: string option; Old: string option; New: string option
          Output: string[]; FormatErrors: string list }
    let parsePathLineSpec (spec: string) : (string * int) option =
        let matched = Regex.Match(spec.Trim(), @"^(?<path>[^\s:]+):(?<line>\d+)$")
        if not matched.Success then None
        else
            match Int32.TryParse(matched.Groups.["line"].Value) with
            | true, value when value > 0 -> Some(matched.Groups.["path"].Value, value)
            | _ -> None
    let parseLog (root: string) (relativePath: string) (kind: LogKind) : ParsedLog option =
        let fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar))
        if not (File.Exists fullPath) then None
        else
            let bytes = File.ReadAllBytes fullPath
            match decodeUtf8 bytes with
            | Error message ->
                Some { RelativePath = relativePath; Bytes = bytes; Lines = [||]; Commit = None; Command = None
                       Spec = None; Old = None; New = None; Output = [||]; FormatErrors = [ "log is not valid UTF-8: " + message ] }
            | Ok text ->
                let lines = splitLines text
                let errors = ResizeArray<string>()
                if text.Contains("\r", ord) then errors.Add "log is not LF (contains CR)"
                let lineAt index : string option = if index < lines.Length then Some lines.[index] else None
                let parseCommit (line: string option) =
                    match line with
                    | Some value ->
                        let matched = Regex.Match(value, @"^commit: ([0-9a-fA-F]{40})$")
                        if matched.Success then Some matched.Groups.[1].Value
                        else
                            errors.Add "line 1 must be 'commit: <40-hex SHA>'"
                            None
                    | None ->
                        errors.Add "missing commit: header line"
                        None
                let parseCommand (line: string option) =
                    match line with
                    | Some value when startsWith "command: " value ->
                        let rest = value.Substring("command: ".Length)
                        if rest.Length = 0 then
                            errors.Add "command: is empty"
                            None
                        else Some rest
                    | Some _ ->
                        errors.Add "line 2 must be 'command: <command>'"
                        None
                    | None ->
                        errors.Add "missing command: header line"
                        None
                let parseSpec (prefix: string) (line: string option) =
                    match line with
                    | Some value when startsWith prefix value ->
                        let rest = value.Substring(prefix.Length)
                        if rest.Trim().Length = 0 then
                            errors.Add(sprintf "%s is empty" (prefix.TrimEnd()))
                            None
                        else Some rest
                    | Some _ ->
                        errors.Add(sprintf "line 3 must start with '%s'" prefix)
                        None
                    | None ->
                        errors.Add(sprintf "missing %s header line" (prefix.TrimEnd()))
                        None
                let commit = parseCommit (lineAt 0)
                let command = parseCommand (lineAt 1)
                match kind with
                | Red ->
                    let spec = parseSpec "mutation: " (lineAt 2)
                    let old =
                        match lineAt 3 with
                        | Some value when startsWith "- " value -> Some(value.Substring(2))
                        | Some _ -> errors.Add "line 4 must start with '- '"; None
                        | None -> errors.Add "missing '- ' line"; None
                    let newLine =
                        match lineAt 4 with
                        | Some value when startsWith "+ " value -> Some(value.Substring(2))
                        | Some _ -> errors.Add "line 5 must start with '+ '"; None
                        | None -> errors.Add "missing '+ ' line"; None
                    let output = if lines.Length > 5 then lines.[5..] else [||]
                    Some { RelativePath = relativePath; Bytes = bytes; Lines = lines; Commit = commit
                           Command = command; Spec = spec; Old = old; New = newLine; Output = output
                           FormatErrors = List.ofSeq errors }
                | Green ->
                    let spec = parseSpec "restored: " (lineAt 2)
                    let output = if lines.Length > 3 then lines.[3..] else [||]
                    Some { RelativePath = relativePath; Bytes = bytes; Lines = lines; Commit = commit
                           Command = command; Spec = spec; Old = None; New = None; Output = output
                           FormatErrors = List.ofSeq errors }
    // ---- Result line parsing ----
    let private durationValue = @"\d+(?:\.\d+)?"
    let private durationToken =
        sprintf @"\(%s(?:ms|s|m\s+%ss|s\s+%sms)\)" durationValue durationValue durationValue
    let private durationSuffix = Regex(@"\s+" + durationToken + @"\s*$")
    let parseTunitResult (raw: string) : (string * string) option =
        let line = DotNet.stripAnsi raw
        let prefixes = [ "passed "; "failed "; "skipped " ]
        match prefixes |> List.tryFind (fun prefix -> line.StartsWith(prefix, ord)) with
        | None -> None
        | Some prefix ->
            let rest = line.Substring(prefix.Length)
            let name = durationSuffix.Replace(rest, "").TrimEnd()
            if String.IsNullOrWhiteSpace name then None else Some(prefix.TrimEnd(), name)
    let private harnessCasePattern = @"[A-Za-z0-9][A-Za-z0-9_.-]*(?:/[A-Za-z0-9][A-Za-z0-9_.-]*)*"
    let private harnessResult = Regex("^(PASS|FAIL) (" + harnessCasePattern + @")(?:[ \t].*)?$")
    let private parseHarnessResult (raw: string) : (string * string) option =
        let matched = harnessResult.Match(DotNet.stripAnsi raw)
        if matched.Success then Some(matched.Groups.[1].Value, matched.Groups.[2].Value) else None
    // ---- Result and summary parsing ----
    type TunitSummary =
        { Total: int option; Failed: int option; Succeeded: int option; Skipped: int option
          DuplicateFields: string list }
        member this.Complete =
            this.DuplicateFields.IsEmpty
            && this.Total.IsSome && this.Failed.IsSome && this.Succeeded.IsSome && this.Skipped.IsSome

    type SummaryReport = { Tunit: TunitSummary list; Harness: (string * string) list }

    let private parseResult line =
        parseTunitResult line |> Option.orElseWith (fun () -> parseHarnessResult line)

    let private harnessVerdictPattern = Regex(@"^([A-Z][A-Z0-9-]*): (PASS|FAIL)(?: \(\d+ cases\))?$")
    let private tunitSummaryHeaderPattern = Regex(@"^Test run summary: (?:Passed|Failed)!$")
    let private summaryFieldPattern = Regex(@"^\s*(?:total|failed|succeeded|passed|skipped):")
    let private isHarnessVerdictLine (line: string) = harnessVerdictPattern.IsMatch line
    let private isSummaryLine (line: string) =
        tunitSummaryHeaderPattern.IsMatch line || summaryFieldPattern.IsMatch line || isHarnessVerdictLine line
    let private isStackFrameLine (line: string) = regex @"^\s+at .+ in .+:\d+$" line
    let private isFromLine (line: string) = regex @"^\s+from " line

    // Each runner invocation in the command must produce its own complete summary.
    let private invocationCount (pattern: string) (command: string) = Regex.Matches(command, pattern).Count
    let private dotnetTestInvocations command = invocationCount @"\bdotnet\s+test\b" command
    let private buildScriptInvocations command = invocationCount @"\bbuild\.fsx\b" command

    // A harness log has one verdict line per build.fsx invocation, all FAIL (red) or PASS (green).
    let private harnessProblem (verdicts: (string * string) list) (command: string) (kind: LogKind) : string option =
        let expected = buildScriptInvocations command
        if verdicts.Length <> expected then
            Some(sprintf "log has %d harness verdict line(s) for %d build.fsx invocation(s)"
                verdicts.Length expected)
        else
            let wrong =
                verdicts
                |> List.tryFind (fun (_, status) -> status <> (if kind = Red then "FAIL" else "PASS"))
            match wrong with
            | Some(name, status) -> Some(sprintf "harness verdict %s: %s contradicts the log" name status)
            | None -> None

    let private tunitStatusProblem (blocks: TunitSummary list) (command: string) (kind: LogKind) : string option =
        let expected = dotnetTestInvocations command
        if blocks.Length <> expected then
            Some(sprintf "log has %d complete TUnit run summary block(s) for %d dotnet test invocation(s)"
                blocks.Length expected)
        else
            let failed = blocks |> List.choose (fun block -> block.Failed)
            if kind = Red then
                if List.contains 0 failed then Some "red summary shows failed: 0" else None
            elif kind = Green then
                failed
                |> List.tryFind (fun value -> value > 0)
                |> Option.map (fun value -> sprintf "green summary shows failed: %d" value)
            else None

    let summaryReport (output: string[]) : SummaryReport =
        let lines = output |> Array.map DotNet.stripAnsi
        let blocks = ResizeArray<TunitSummary>()
        let verdicts = ResizeArray<string * string>()
        let fieldPattern = Regex(@"^\s*(total|failed|succeeded|passed|skipped):\s*(\d+)\s*$")

        let mutable index = 0
        while index < lines.Length do
            let line = lines.[index]
            if tunitSummaryHeaderPattern.IsMatch line then
                let mutable fields = Map.empty
                let duplicates = ResizeArray<string>()
                let mutable cursor = index + 1
                let mutable keep = true
                while cursor < lines.Length && keep do
                    let matched = fieldPattern.Match lines.[cursor]
                    match if matched.Success then Int32.TryParse matched.Groups.[2].Value else (false, 0) with
                    | true, value ->
                        let name = matched.Groups.[1].Value
                        if Map.containsKey name fields then
                            if not (duplicates.Contains name) then
                                duplicates.Add name
                        fields <- Map.add name value fields
                        cursor <- cursor + 1
                    | false, _ -> keep <- false
                let pick name = Map.tryFind name fields
                let succeeded = pick "succeeded" |> Option.orElseWith (fun () -> pick "passed")
                blocks.Add
                    { Total = pick "total"
                      Failed = pick "failed"
                      Succeeded = succeeded
                      Skipped = pick "skipped"
                      DuplicateFields = List.ofSeq duplicates }
                index <- cursor
            else
                let matched = harnessVerdictPattern.Match line
                if matched.Success then
                    verdicts.Add(matched.Groups.[1].Value, matched.Groups.[2].Value)
                index <- index + 1
        { Tunit = List.ofSeq blocks; Harness = List.ofSeq verdicts }

    // Completeness, duplicate fields, invocation count and outcome status fail closed.
    let summaryProblem (output: string[]) (command: string) (kind: LogKind) : string option =
        let lines = output |> Array.map DotNet.stripAnsi
        let hasTunit = lines |> Array.exists (fun line -> parseTunitResult line |> Option.isSome)
        let hasHarness = lines |> Array.exists (fun line -> parseHarnessResult line |> Option.isSome)
        let report = summaryReport output
        let mutable problem : string option = None
        if dotnetTestInvocations command > 0 || hasTunit || not report.Tunit.IsEmpty then
            match report.Tunit with
            | [] -> problem <- Some "log has no complete TUnit run summary"
            | blocks ->
                match blocks |> List.tryFind (fun block -> not block.Complete) with
                | Some block ->
                    let duplicates = block.DuplicateFields
                    let missing =
                        [ if block.Total.IsNone then "total"
                          if block.Failed.IsNone then "failed"
                          if block.Succeeded.IsNone then "succeeded"
                          if block.Skipped.IsNone then "skipped" ]
                    if not duplicates.IsEmpty then
                        problem <- Some(sprintf "TUnit run summary repeats field(s): %s" (String.concat ", " duplicates))
                    else
                        problem <- Some(sprintf "TUnit run summary is missing: %s" (String.concat ", " missing))
                | None ->
                    let error = tunitStatusProblem blocks command kind
                    match error with
                    | Some message -> problem <- Some message
                    | None -> ()
        if problem.IsNone && (buildScriptInvocations command > 0 || hasHarness || not report.Harness.IsEmpty) then
            match report.Harness with
            | [] -> problem <- Some "log has no SELF-TEST summary line"
            | verdicts -> problem <- harnessProblem verdicts command kind
        problem
    type Cite =
        { Raw: string; Harness: string option; NamespaceName: string option; ClassName: string option
          MethodName: string option; Args: string option; Display: string option; Valid: bool }
    let private harnessCitePattern = "^harness:" + harnessCasePattern + "$"
    let parseCite (raw: string) : Cite =
        let text = stripTicks raw
        if regex harnessCitePattern text then
            { Raw = text; Harness = Some(text.Substring("harness:".Length)); NamespaceName = None; ClassName = None
              MethodName = None; Args = None; Display = None; Valid = true }
        else
            let paren = text.IndexOf('(')
            let prefix, args =
                if paren >= 0 then
                    if endsWith ")" text && paren < text.Length - 1 then
                        text.Substring(0, paren), Some(text.Substring(paren + 1, text.Length - paren - 2))
                    else text, None
                else text, None
            let segments = prefix.Split('.')
            let validSegments =
                segments.Length >= 3
                && segments |> Array.forall (fun segment -> regex @"^[A-Za-z_][A-Za-z0-9_]*$" segment)
            let grammarValid =
                validSegments
                && (not (text.Contains("(")) || (paren >= 0 && endsWith ")" text))
                && (args |> Option.forall (fun value -> value.Length > 0 && not (value.Contains("\n"))))
            if not grammarValid then
                { Raw = text; Harness = None; NamespaceName = None; ClassName = None
                  MethodName = None; Args = None; Display = None; Valid = false }
            else
                let methodName = segments.[segments.Length - 1]
                let className = segments.[segments.Length - 2]
                let namespaceName = String.Join(".", segments.[0 .. segments.Length - 3])
                let display = match args with Some value -> methodName + "(" + value + ")" | None -> methodName
                { Raw = text; Harness = None; NamespaceName = Some namespaceName; ClassName = Some className
                  MethodName = Some methodName; Args = args; Display = Some display; Valid = true }
    let splitCites (cell: string) : string list =
        let text = cell.Replace("`", "").Trim()
        if text.Length = 0 then [ "" ]
        else text.Split([| "; " |], StringSplitOptions.None) |> Array.map stripTicks |> Array.toList
    let sizeProblem (log: ParsedLog) : string option =
        if log.Bytes.Length > 65536 then Some(sprintf "log is %d bytes (limit 65536)" log.Bytes.Length)
        elif log.Lines.Length > 600 then Some(sprintf "log has %d lines (limit 600)" log.Lines.Length)
        else
            let marker = Regex(@"^\[\.\.\. [1-9][0-9]* lines trimmed \.\.\.\]$")
            let markerLike (line: string) = line.Trim().StartsWith("[...", ord) && line.Trim().Contains("lines trimmed", ord)
            let mutable problem : string option = None
            for index = 0 to log.Lines.Length - 1 do
                let line = (DotNet.stripAnsi log.Lines.[index]).Trim()
                if problem.IsNone && markerLike line then
                    problem <-
                        Some(
                            if marker.IsMatch line then sprintf "trim marker is not allowed at line %d" (index + 1)
                            else sprintf "malformed trim marker: %s" line
                        )
            problem
    let failedResults output =
        output |> Array.choose parseResult
        |> Array.filter (fun (status, _) -> status = "failed" || status = "FAIL")
        |> Array.toList

    let resultSignature (output: string[]) =
        let normalize (line: string) =
            let noDuration = Regex.Replace(line, durationToken + @"|\[" + durationValue + @"s\]", "")
            Regex.Replace(noDuration, @"(?i)[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|[0-9a-f]{32,}", "<hex>").TrimEnd()

        let lines = output |> Array.map DotNet.stripAnsi
        let results = lines |> Array.map parseResult
        let isBoundary line =
            (parseResult line).IsSome || isSummaryLine line
            || isStackFrameLine line || isFromLine line
        let entries =
            results
            |> Array.mapi (fun index result ->
                result |> Option.map (fun (status, _) ->
                    let resultLine = normalize lines.[index]
                    if status <> "failed" && status <> "FAIL" then resultLine
                    else
                        lines.[index + 1..]
                        |> Seq.takeWhile (fun line -> not (isBoundary line))
                        |> Seq.filter (fun line -> not (regex @"^\s*duration:" line))
                        |> Seq.map normalize
                        |> Seq.append [ resultLine ]
                        |> String.concat "\n"))
            |> Array.choose id
            |> Array.sortWith (fun left right -> StringComparer.Ordinal.Compare(left, right))
            |> Array.toList
        let summary =
            lines
            |> Array.filter (fun line -> summaryFieldPattern.IsMatch line || isHarnessVerdictLine line)
            |> Array.map (fun line -> normalize (line.TrimStart())) |> Array.toList
        entries, summary

    let summaryFailed (output: string[]) : int option =
        match (summaryReport output).Tunit with
        | [ block ] when block.Complete -> block.Failed
        | _ -> None

    let tunitResults (output: string[]) : (string * string) list =
        output |> Array.choose parseTunitResult |> Array.toList

    let harnessResults (output: string[]) : (string * string) list =
        output |> Array.choose parseHarnessResult |> Array.toList

    let hasOnlyStatus status name results =
        results |> List.filter (fun (_, candidate) -> candidate = name) = [ (status, name) ]

    let filterValue (command: string) : string option =
        let matched = Regex.Match(command, @"--treenode-filter(?:=|\s+)(?:""([^""]*)""|'([^']*)'|(\S+))")
        if not matched.Success then None
        elif matched.Groups.[1].Success then Some matched.Groups.[1].Value
        elif matched.Groups.[2].Success then Some matched.Groups.[2].Value
        else Some matched.Groups.[3].Value

    let filterConfirmsClass (filter: string) (namespaceName: string) (className: string) : bool =
        let segments = filter.Split('/') |> Array.filter (fun segment -> segment.Length > 0)
        segments.Length >= 3 && segments.[0] = "*"
        && String.Equals(segments.[1], namespaceName, ord) && String.Equals(segments.[2], className, ord)

    let stackFrameConfirms (output: string[]) (namespaceName: string) (className: string) (methodName: string) (display: string) : bool =
        let needle = sprintf "at %s.%s.%s(" namespaceName className methodName
        let mutable index = 0
        let mutable found = false
        while index < output.Length && not found do
            match parseTunitResult output.[index] with
            | Some(status, name) when status = "failed" && name = display ->
                let mutable cursor = index + 1
                let mutable keep = true
                while cursor < output.Length && keep do
                    let raw = output.[cursor]
                    let cleaned = DotNet.stripAnsi raw
                    let line = cleaned.Trim()
                    if (parseResult raw).IsSome || isSummaryLine cleaned
                       || line.StartsWith("Exit code:", ord) then
                        keep <- false
                    else
                        if cleaned.Length > 0 && Char.IsWhiteSpace(cleaned.[0]) && line.StartsWith(needle, ord) then found <- true
                        cursor <- cursor + 1
            | _ -> ()
            index <- index + 1
        found
