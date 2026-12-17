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
    let private harnessResult = Regex(@"^(PASS|FAIL) ([A-Za-z0-9][A-Za-z0-9_.-]*)(?:[ \t].*)?$")
    let private parseHarnessResult (raw: string) : (string * string) option =
        let matched = harnessResult.Match(DotNet.stripAnsi raw)
        if matched.Success then Some(matched.Groups.[1].Value, matched.Groups.[2].Value) else None
    // ---- Shared output region classification ----
    type OutputRegion =
        | Prelude | ResultLine | PassingNoise | AssertionBlock
        | FailedTail | RunFooter | SummaryBlock | AfterSummary

    type TunitSummary =
        { Total: int option; Failed: int option; Succeeded: int option; Skipped: int option }
        member this.Complete =
            this.Total.IsSome && this.Failed.IsSome && this.Succeeded.IsSome && this.Skipped.IsSome

    type SummaryReport = { Tunit: TunitSummary list; Harness: (string * string) list }

    let private parseResult line =
        parseTunitResult line |> Option.orElseWith (fun () -> parseHarnessResult line)

    let private isTrimmableRegion (region: OutputRegion) : bool =
        let allowed =
            let check () =
                let mutable result = false
                match region with
                | Prelude | PassingNoise | RunFooter -> result <- true
                | _ -> ()
                result
            check ()
        allowed
    type private RegionState =
        | StateBeforeFirstResult | StateAfterPassing | StateAfterFailedBlock | StateAfterFailedTail
        | StateInRunFooter | StateInSummary | StateAfterSummary

    let private harnessVerdictPattern = Regex(@"^([A-Z][A-Z0-9-]*): (PASS|FAIL)(?: \(\d+ cases\))?$")
    let private tunitSummaryHeaderPattern = Regex(@"^Test run summary: (?:Passed|Failed)!$")
    let private summaryFieldPattern = Regex(@"^\s*(?:total|failed|succeeded|passed|skipped):")
    let private suiteStatusPattern =
        Regex(@"^\S.*\.dll \([^)]+\) (?:passed|failed with \d+ error\(s\))(?: \[[^\]]*\])? \([^)]*\)$")
    let private isHarnessVerdictLine (line: string) = harnessVerdictPattern.IsMatch line
    let private isSummaryLine (line: string) =
        tunitSummaryHeaderPattern.IsMatch line || summaryFieldPattern.IsMatch line || isHarnessVerdictLine line
    let private isStackFrameLine (line: string) = regex @"^\s+at .+ in .+:\d+$" line
    let private isFromLine (line: string) = regex @"^\s+from " line
    let private isSuiteStatusLine (line: string) = suiteStatusPattern.IsMatch line

    let classifyOutput (output: string[]) : OutputRegion[] =
        let lines = output |> Array.map DotNet.stripAnsi
        let regions = Array.zeroCreate lines.Length
        let mutable state = StateBeforeFirstResult
        for index = 0 to lines.Length - 1 do
            let line = lines.[index]
            let next =
                match parseResult line with
                | Some(status, _) ->
                    ResultLine, (if status = "failed" || status = "FAIL" then StateAfterFailedBlock else StateAfterPassing)
                | None when isSummaryLine line -> SummaryBlock, StateInSummary
                | None ->
                    match state with
                    | StateBeforeFirstResult -> Prelude, StateBeforeFirstResult
                    | StateAfterPassing -> PassingNoise, StateAfterPassing
                    | StateAfterFailedBlock ->
                        if isStackFrameLine line || isFromLine line then FailedTail, StateAfterFailedTail
                        else AssertionBlock, StateAfterFailedBlock
                    | StateAfterFailedTail ->
                        if isSuiteStatusLine line then RunFooter, StateInRunFooter
                        else FailedTail, StateAfterFailedTail
                    | StateInRunFooter -> RunFooter, StateInRunFooter
                    | StateInSummary | StateAfterSummary ->
                        // Everything after a summary stays non-trimmable until the next result.
                        AfterSummary, StateAfterSummary
            regions.[index] <- fst next
            state <- snd next
        regions

    let summaryReport (output: string[]) : SummaryReport =
        let lines = output |> Array.map DotNet.stripAnsi
        let regions = classifyOutput output
        let blocks = ResizeArray<TunitSummary>()
        let verdicts = ResizeArray<string * string>()
        let fieldPattern = Regex(@"^\s*(total|failed|succeeded|passed|skipped):\s*(\d+)\s*$")
        let mutable index = 0
        while index < lines.Length do
            let line = lines.[index]
            if regions.[index] = SummaryBlock && tunitSummaryHeaderPattern.IsMatch line then
                let mutable fields = Map.empty
                let mutable cursor = index + 1
                let mutable keep = true
                while cursor < lines.Length && keep do
                    let matched = fieldPattern.Match lines.[cursor]
                    match if matched.Success then Int32.TryParse matched.Groups.[2].Value else (false, 0) with
                    | true, value -> fields <- fields.Add(matched.Groups.[1].Value, value); cursor <- cursor + 1
                    | false, _ -> keep <- false
                let pick name = Map.tryFind name fields
                blocks.Add { Total = pick "total"; Failed = pick "failed"; Succeeded = pick "succeeded" |> Option.orElseWith (fun () -> pick "passed"); Skipped = pick "skipped" }
                index <- cursor
            else
                let matched = harnessVerdictPattern.Match line
                if regions.[index] = SummaryBlock && matched.Success then
                    verdicts.Add(matched.Groups.[1].Value, matched.Groups.[2].Value)
                index <- index + 1
        { Tunit = List.ofSeq blocks; Harness = List.ofSeq verdicts }

    let summaryProblem (output: string[]) (kind: LogKind) : string option =
        let lines = output |> Array.map DotNet.stripAnsi
        let hasTunit = lines |> Array.exists (fun line -> parseTunitResult line |> Option.isSome)
        let hasHarness = lines |> Array.exists (fun line -> parseHarnessResult line |> Option.isSome)
        if not hasTunit && not hasHarness then None
        else
            let mutable problem : string option = None
            let report = summaryReport output
            if hasTunit then
                match report.Tunit with
                | [] -> problem <- Some "log has no complete TUnit run summary"
                | blocks ->
                    match blocks |> List.tryFind (fun block -> not block.Complete) with
                    | Some block ->
                        let missing =
                            [ if block.Total.IsNone then "total"
                              if block.Failed.IsNone then "failed"
                              if block.Succeeded.IsNone then "succeeded"
                              if block.Skipped.IsNone then "skipped" ]
                        problem <- Some(sprintf "TUnit run summary is missing: %s" (String.concat ", " missing))
                    | None ->
                        let failed = blocks |> List.choose (fun block -> block.Failed)
                        if kind = Red && List.contains 0 failed then problem <- Some "red summary shows failed: 0"
                        if kind = Green then
                            failed |> List.tryFind (fun value -> value > 0)
                            |> Option.iter (fun value -> problem <- Some(sprintf "green summary shows failed: %d" value))
            else
                match report.Harness with
                | [] -> problem <- Some "log has no SELF-TEST summary line"
                | verdicts ->
                    match verdicts |> List.tryFind (fun (_, status) -> status <> (if kind = Red then "FAIL" else "PASS")) with
                    | Some(name, status) -> problem <- Some(sprintf "harness verdict %s: %s contradicts the log" name status)
                    | None -> ()
            problem
    type Cite =
        { Raw: string; Harness: string option; NamespaceName: string option; ClassName: string option
          MethodName: string option; Args: string option; Display: string option; Valid: bool }
    let parseCite (raw: string) : Cite =
        let text = stripTicks raw
        if regex @"^harness:[A-Za-z0-9][A-Za-z0-9_.-]*$" text then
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
            let headerCount = log.Lines.Length - log.Output.Length
            let regions = classifyOutput log.Output
            let mutable problem : string option = None
            let report message = if problem.IsNone then problem <- Some message
            for index = 0 to headerCount - 1 do
                if markerLike log.Lines.[index] then
                    report (sprintf "trim marker is in the log header at line %d" (index + 1))
            let mutable previousMarker = false
            for index = 0 to log.Output.Length - 1 do
                let line = log.Output.[index]
                if markerLike line then
                    if not (marker.IsMatch line) then
                        report (sprintf "malformed trim marker: %s" (line.Trim()))
                    elif previousMarker then
                        report "two trim markers are adjacent; a removed span must be exactly one marker line"
                    elif not (isTrimmableRegion regions.[index]) then
                        match regions.[index] with
                        | AssertionBlock ->
                            report (sprintf "trim marker is inside a failed result's assertion block at output line %d" (index + 1))
                        | region ->
                            report (sprintf "trim marker is outside a trimmable region (%A) at output line %d" region (index + 1))
                    previousMarker <- true
                else previousMarker <- false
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
        let regions = classifyOutput output
        let entries =
            results
            |> Array.mapi (fun index result ->
                result |> Option.map (fun (status, _) ->
                    let resultLine = normalize lines.[index]
                    if status <> "failed" && status <> "FAIL" then resultLine
                    else
                        lines.[index + 1..]
                        |> Seq.indexed
                        |> Seq.takeWhile (fun (offset, _) -> regions.[index + 1 + offset] = AssertionBlock)
                        |> Seq.map snd
                        |> Seq.filter (fun line ->
                            not (regex @"^\[\.\.\. \d+ lines trimmed \.\.\.\]$" line)
                            && not (regex @"^\s*duration:" line))
                        |> Seq.map normalize
                        |> Seq.append [ resultLine ]
                        |> String.concat "\n"))
            |> Array.choose id
            |> Array.sortWith (fun left right -> StringComparer.Ordinal.Compare(left, right))
            |> Array.toList
        let summary =
            lines
            |> Array.mapi (fun index line -> index, line)
            |> Array.filter (fun (index, line) ->
                regions.[index] = SummaryBlock && (summaryFieldPattern.IsMatch line || isHarnessVerdictLine line))
            |> Array.map snd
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
