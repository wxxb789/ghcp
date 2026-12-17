namespace Ghcp.Harness

module EvidenceGuard =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Text
    open System.Text.RegularExpressions

    type EvidenceFinding = { Rule: string; Path: string; Line: int; Message: string }

    type BaseInfo =
        { BaseCommit: string option
          MergeBase: string option
          Source: string
          EnvError: string option
          Unresolved: bool }

    type EvidenceState =
        { Base: BaseInfo
          Frozen: string list
          Bootstrap: bool
          HeadFrozen: string list
          MergedIds: string list
          Warnings: string list
          CanonicalTables: int
          RedRows: int
          Findings: EvidenceFinding list }

    [<Literal>]
    let private EvidenceDirectory = "docs/evidence"

    [<Literal>]
    let private FrozenRelative = ".harness/evidence-frozen.txt"

    [<Literal>]
    let private LegacyRelative = ".harness/evidence-legacy.txt"

    let private ord = StringComparison.Ordinal
    let private startsWith (prefix: string) (value: string) = value.StartsWith(prefix, ord)
    let private endsWith (suffix: string) (value: string) = value.EndsWith(suffix, ord)
    let private contains (part: string) (value: string) = value.Contains(part, ord)
    let private regex (pattern: string) (value: string) = Regex.IsMatch(value, pattern)
    let private finding rule path line message : EvidenceFinding =
        { Rule = rule; Path = path; Line = line; Message = message }

    let private normalizePath (path: string) : string =
        Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/')
    let private gitCache = Dictionary<string * string, int * string * string>()
    let private gitRaw (root: string) (arguments: string list) : int * string * string =
        let key = normalizePath root, String.Join("\u0000", arguments)
        match gitCache.TryGetValue key with
        | true, value -> value
        | _ ->
            let result = Proc.runCaptureIn root "git" arguments
            let value = result.ExitCode, result.Stdout, result.Stderr
            gitCache.[key] <- value
            value
    let private isRepoRoot (root: string) : bool =
        let marker = Path.Combine(root, ".git")
        if not (Directory.Exists marker) && not (File.Exists marker) then false
        else
            let code, stdout, _ = gitRaw root [ "rev-parse"; "--show-toplevel" ]
            code = 0 && String.Equals(normalizePath (stdout.Trim()), normalizePath root, StringComparison.OrdinalIgnoreCase)

    let private splitLines (text: string) : string[] =
        if text.Length = 0 then [||]
        else
            let parts = text.Split('\n')
            if parts.Length > 0 && parts.[parts.Length - 1] = "" then Array.sub parts 0 (parts.Length - 1) else parts

    let private decodeUtf8 (bytes: byte[]) : Result<string, string> =
        try Ok((UTF8Encoding(false, true)).GetString bytes) with ex -> Error ex.Message
    let private stripTicks (text: string) : string =
        let trimmed = text.Trim()
        if trimmed.Length >= 2 && trimmed.StartsWith("`", ord) && trimmed.EndsWith("`", ord) then
            trimmed.Substring(1, trimmed.Length - 2).Trim()
        else trimmed
    let parseStemList (text: string) : string list =
        text.Replace("\r\n", "\n").Split('\n')
        |> Array.map (fun line -> line.Trim())
        |> Array.filter (fun line -> line.Length > 0 && not (line.StartsWith("#", ord)))
        |> Array.toList
    /// Base is `GHCP_EVIDENCE_BASE` (env), else `origin/main`, else `main`; only a repository root has history.
    let resolveBase (root: string) : BaseInfo =
        let repo = isRepoRoot root
        let resolveCommit (reference: string) =
            if not repo then None
            else
                let code, stdout, _ = gitRaw root [ "rev-parse"; "--verify"; reference + "^{commit}" ]
                if code = 0 then Some(stdout.Trim()) else None
        let mergeBase (commit: string) =
            if not repo then None
            else
                let code, stdout, _ = gitRaw root [ "merge-base"; "HEAD"; commit ]
                if code = 0 then Some(stdout.Trim()) else None
        let envValue = Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        if not (String.IsNullOrWhiteSpace envValue) then
            let reference = envValue.Trim()
            match resolveCommit reference with
            | None ->
                { BaseCommit = None; MergeBase = None; Source = "env"
                  EnvError = Some(sprintf "GHCP_EVIDENCE_BASE=%s does not resolve to a commit" reference); Unresolved = true }
            | Some commit ->
                match mergeBase commit with
                | Some merge ->
                    { BaseCommit = Some commit; MergeBase = Some merge; Source = "env"; EnvError = None; Unresolved = false }
                | None ->
                    { BaseCommit = Some commit; MergeBase = None; Source = "env"
                      EnvError = Some(sprintf "GHCP_EVIDENCE_BASE=%s has no merge base with HEAD" reference)
                      Unresolved = true }
        else
            let tryReference name =
                match resolveCommit name with
                | None -> None
                | Some commit ->
                    match mergeBase commit with
                    | Some merge -> Some(commit, merge)
                    | None -> None
            let resolved =
                if not repo then None
                else
                    match tryReference "origin/main" with
                    | Some pair -> Some("origin/main", pair)
                    | None ->
                        match tryReference "main" with
                        | Some pair -> Some("main", pair)
                        | None -> None
            match resolved with
            | Some(source, (commit, merge)) ->
                { BaseCommit = Some commit; MergeBase = Some merge; Source = source; EnvError = None; Unresolved = false }
            | None ->
                { BaseCommit = None; MergeBase = None; Source = "none"; EnvError = None; Unresolved = true }
    let headFrozenStems (root: string) : string list =
        let path = Path.Combine(root, FrozenRelative.Replace('/', Path.DirectorySeparatorChar))
        if File.Exists path then parseStemList (File.ReadAllText path) else []
    let private frozenAtCommit (root: string) (commit: string) : string list option =
        if not (isRepoRoot root) then None
        else
            let code, stdout, _ = gitRaw root [ "show"; commit + ":" + FrozenRelative ]
            if code = 0 then Some(parseStemList stdout) else None
    let private squashTitle = Regex(@"^[a-z]+(\([^)]*\))?: Goal (\d{4}[a-z]?)\b.* \(#\d+\)$", RegexOptions.Compiled)
    let mergedGoalIdsAt (root: string) (mergeBase: string) : string list =
        if not (isRepoRoot root) then []
        else
            let code, stdout, _ = gitRaw root [ "log"; "--first-parent"; "--format=%s"; mergeBase ]
            if code <> 0 then []
            else
                stdout.Split('\n')
                |> Array.map (fun line -> line.TrimEnd('\r'))
                |> Array.choose (fun subject ->
                    let matched = squashTitle.Match subject
                    if matched.Success then Some(matched.Groups.[2].Value) else None)
                |> Array.toList
    let stemId (stem: string) : string =
        match stem.IndexOf('-') with
        | -1 -> stem
        | index -> stem.Substring(0, index)
    /// Frozen set is read at the base; bootstrap is the head list intersected with goals merged at the base.
    let frozenFor (root: string) (baseInfo: BaseInfo) : string list * bool =
        match baseInfo.MergeBase with
        | None -> [], false
        | Some merge ->
            match frozenAtCommit root merge with
            | Some stems -> stems, false
            | None ->
                let merged = mergedGoalIdsAt root merge |> Set.ofList
                headFrozenStems root |> List.filter (fun stem -> merged.Contains(stemId stem)), true
    let private warningsFor (root: string) (baseInfo: BaseInfo) (headStems: string list) : string list =
        match baseInfo.MergeBase with
        | None -> []
        | Some merge ->
            let mergedAtBase = mergedGoalIdsAt root merge |> Set.ofList
            let parentStems = frozenAtCommit root (merge + "^") |> Option.defaultValue []
            let parentSet = Set.ofList parentStems
            let added = headStems |> List.filter (fun stem -> not (parentSet.Contains stem))
            let subject =
                if isRepoRoot root then
                    let code, stdout, _ = gitRaw root [ "log"; "-1"; "--format=%s"; "HEAD" ]
                    if code = 0 then Some(stdout.Trim()) else None
                else None
            added
            |> List.filter (fun stem ->
                let id = stemId stem
                let alreadyMerged = mergedAtBase.Contains id
                let titleMatches =
                    match subject with
                    | Some value ->
                        let matched = squashTitle.Match value
                        matched.Success && matched.Groups.[2].Value = id
                    | None -> false
                not alreadyMerged && not titleMatches)
            |> List.map (fun stem -> sprintf "WARN squash title does not mark goal %s merged" stem)
    // ---- Markdown tables and rows ----
    type private MarkdownTable =
        { Path: string; HeaderLine: int; Section: string; Header: string list; Rows: (int * string list) list }
    type private Row =
        { GoalStem: string; EvidencePath: string; Line: int; Id: string; Mutation: string
          Test: string; RedCell: string; GreenCell: string; Result: string }
    let private splitCells (line: string) : string list =
        let trimmed = line.Trim()
        let trimmed = if trimmed.StartsWith("|", ord) then trimmed.Substring(1) else trimmed
        let trimmed = if trimmed.EndsWith("|", ord) then trimmed.Substring(0, trimmed.Length - 1) else trimmed
        trimmed.Split('|') |> Array.map (fun cell -> cell.Trim()) |> Array.toList
    let private isSeparatorCells (cells: string list) : bool =
        not cells.IsEmpty && cells |> List.forall (fun cell -> regex @"^:?-{3,}:?$" (cell.Trim()))
    let private isTableStart (line: string) (next: string) : bool =
        line.Contains("|") && next.Contains("|") && line.Trim().Length > 0
        && not (isSeparatorCells (splitCells line)) && isSeparatorCells (splitCells next)
    let private parseTables (relativePath: string) (lines: string[]) : MarkdownTable list =
        let tables = ResizeArray<MarkdownTable>()
        let mutable section = ""
        let mutable index = 0
        while index < lines.Length do
            let line = lines.[index]
            let trimmed = line.Trim()
            if trimmed.StartsWith("#", ord) then
                section <- trimmed
                index <- index + 1
            elif index + 1 < lines.Length && isTableStart line lines.[index + 1] then
                let header = splitCells line
                let rows = ResizeArray<int * string list>()
                let mutable cursor = index + 2
                let mutable keep = true
                while cursor < lines.Length && keep do
                    let row = lines.[cursor]
                    let rowTrimmed = row.Trim()
                    if rowTrimmed.Length = 0 || not (row.Contains("|")) || rowTrimmed.StartsWith("#", ord) then
                        keep <- false
                    elif isSeparatorCells (splitCells row) then cursor <- cursor + 1
                    else
                        rows.Add(cursor + 1, splitCells row)
                        cursor <- cursor + 1
                tables.Add { Path = relativePath; HeaderLine = index + 1; Section = section; Header = header; Rows = List.ofSeq rows }
                index <- cursor
            else index <- index + 1
        List.ofSeq tables
    let private markdownFiles (root: string) : string list =
        let directory = Path.Combine(root, EvidenceDirectory.Replace('/', Path.DirectorySeparatorChar))
        if not (Directory.Exists directory) then []
        else
            Directory.EnumerateFiles(directory, "*.md", SearchOption.AllDirectories)
            |> Seq.map (fun path -> Path.GetRelativePath(root, path).Replace('\\', '/'))
            |> Seq.sort
            |> Seq.toList
    let private evidenceKey (relativePath: string) : string =
        let prefix = EvidenceDirectory + "/"
        if relativePath.StartsWith(prefix, ord) then relativePath.Substring(prefix.Length) else relativePath
    let private legacyFiles (root: string) : Set<string> =
        let path = Path.Combine(root, LegacyRelative.Replace('/', Path.DirectorySeparatorChar))
        if not (File.Exists path) then Set.empty
        else
            File.ReadAllLines path
            |> Array.map (fun line ->
                let cut = match line.IndexOf('#') with -1 -> line | hash -> line.Substring(0, hash)
                cut.Trim().Replace('\\', '/'))
            |> Array.filter (fun line -> line.Length > 0)
            |> Array.map (fun line ->
                if line.StartsWith(EvidenceDirectory + "/", ord) then line.Substring(EvidenceDirectory.Length + 1) else line)
            |> Set.ofArray
    let private canonicalHeader = [ "Id"; "Mutation"; "Test"; "Red log"; "Green log"; "Result" ]
    let private goalStemOfEvidence (relativePath: string) : string = Path.GetFileNameWithoutExtension relativePath
    let private collectTables (root: string) =
        let legacy = legacyFiles root
        let findings = ResizeArray<EvidenceFinding>()
        let rows = ResizeArray<Row>()
        let mutable canonicalTables = 0
        let mutable redRows = 0
        for relativePath in markdownFiles root do
            let fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar))
            let isLegacy = legacy.Contains(evidenceKey relativePath)
            for table in parseTables relativePath (File.ReadAllLines fullPath) do
                let canonical = table.Header = canonicalHeader
                let hasMutationHeader = table.Header |> List.exists (fun cell -> cell.Contains("Mutation", ord))
                if canonical then
                    canonicalTables <- canonicalTables + 1
                    if isLegacy then
                        findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine "listed legacy evidence file contains a canonical mutation table")
                    else
                        if table.Section <> "## Mutation proofs" then
                            findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine "canonical mutation table must sit under '## Mutation proofs'")
                        let stem = goalStemOfEvidence relativePath
                        for lineNumber, cells in table.Rows do
                            if cells.Length < 6 then
                                findings.Add(finding "MUT.format" relativePath lineNumber "mutation table row must have 6 cells")
                            else
                                let row =
                                    { GoalStem = stem; EvidencePath = relativePath; Line = lineNumber; Id = stripTicks cells.[0]
                                      Mutation = cells.[1]; Test = cells.[2]; RedCell = cells.[3]; GreenCell = cells.[4]
                                      Result = stripTicks cells.[5] }
                                if row.Result = "red" then redRows <- redRows + 1
                                rows.Add row
                elif hasMutationHeader && not isLegacy then
                    findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine
                        (sprintf "mutation table header is not canonical: %s" (String.concat " | " table.Header)))
        List.ofSeq findings, List.ofSeq rows, canonicalTables, redRows
    // ---- Log parsing ----
    type private LogKind = Red | Green
    type private ParsedLog =
        { RelativePath: string; Bytes: byte[]; Text: string; Lines: string[]
          Commit: string option; Command: string option; Spec: string option; Old: string option; New: string option
          Output: string[]; FormatErrors: string list }
    let private parsePathLineSpec (spec: string) : (string * int) option =
        let matched = Regex.Match(spec.Trim(), @"^(?<path>[^\s:]+):(?<line>\d+)$")
        if not matched.Success then None
        else
            match Int32.TryParse(matched.Groups.["line"].Value) with
            | true, value when value > 0 -> Some(matched.Groups.["path"].Value, value)
            | _ -> None
    let private parseLog (root: string) (relativePath: string) (kind: LogKind) : ParsedLog option =
        let fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar))
        if not (File.Exists fullPath) then None
        else
            let bytes = File.ReadAllBytes fullPath
            match decodeUtf8 bytes with
            | Error message ->
                Some { RelativePath = relativePath; Bytes = bytes; Text = ""; Lines = [||]; Commit = None; Command = None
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
                    Some { RelativePath = relativePath; Bytes = bytes; Text = text; Lines = lines; Commit = commit
                           Command = command; Spec = spec; Old = old; New = newLine; Output = output
                           FormatErrors = List.ofSeq errors }
                | Green ->
                    let spec = parseSpec "restored: " (lineAt 2)
                    let output = if lines.Length > 3 then lines.[3..] else [||]
                    Some { RelativePath = relativePath; Bytes = bytes; Text = text; Lines = lines; Commit = commit
                           Command = command; Spec = spec; Old = None; New = None; Output = output
                           FormatErrors = List.ofSeq errors }
    let private isNotRunCell (cell: string) : bool = String.Equals(stripTicks cell, "not run", ord)
    let private linkTarget (cell: string) : string option =
        let matched = Regex.Match(cell, @"\]\(\s*<?([^)>\s]+)>?(?:\s+""[^""]*"")?\s*\)")
        if matched.Success then Some matched.Groups.[1].Value
        else
            let raw = stripTicks cell
            if raw.Length = 0 then None else Some raw
    let private resolveEvidenceLink (root: string) (evidencePath: string) (goalStem: string) (target: string) : string option =
        if target.StartsWith("/", ord) || target.StartsWith("\\", ord) || Path.IsPathRooted target || regex @"^[A-Za-z]:" target then None
        else
            let evidenceDir = Path.GetDirectoryName(evidencePath)
            let baseDirectory =
                if String.IsNullOrEmpty evidenceDir then Path.Combine(root, goalStem)
                else Path.Combine(root, evidenceDir.Replace('/', Path.DirectorySeparatorChar), goalStem)
            let combined = Path.GetFullPath(Path.Combine(baseDirectory, target.Replace('/', Path.DirectorySeparatorChar)))
            let rootFull = Path.GetFullPath root
            let rootPrefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + string Path.DirectorySeparatorChar
            if not (combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) then None
            else Some(Path.GetRelativePath(root, combined).Replace('\\', '/'))
    let private expectedLogPath (row: Row) (kind: LogKind) : string =
        let suffix = if kind = Red then ".red.txt" else ".green.txt"
        let evidenceDir = Path.GetDirectoryName(row.EvidencePath).Replace('\\', '/')
        let baseDirectory = if String.IsNullOrEmpty evidenceDir then EvidenceDirectory else evidenceDir
        baseDirectory + "/" + row.GoalStem + "/mutations/" + row.Id + suffix
    let private logIdValid (id: string) : bool = regex @"^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$" id
    // ---- Result line parsing ----
    let private durationSuffix =
        Regex(@"\s+\((?:\d+(?:\.\d+)?\s*ms|\d+(?:\.\d+)?\s*s|\d+\s*s\s+\d+\s*ms)\)\s*$", RegexOptions.Compiled)
    let private parseTunitResult (raw: string) : (string * string) option =
        let line = DotNet.stripAnsi(raw).Trim()
        let prefixes = [ "passed "; "failed "; "skipped " ]
        match prefixes |> List.tryFind (fun prefix -> line.StartsWith(prefix, ord)) with
        | None -> None
        | Some prefix ->
            let rest = line.Substring(prefix.Length)
            Some(prefix.TrimEnd(), durationSuffix.Replace(rest, "").TrimEnd())
    let private parseHarnessResult (raw: string) : (string * string) option =
        let line = DotNet.stripAnsi(raw).Trim()
        let parse (prefix: string) (status: string) =
            if not (line.StartsWith(prefix, ord)) then None
            else
                let token = line.Substring(prefix.Length).Split([| ' '; '(' |], StringSplitOptions.RemoveEmptyEntries) |> Array.tryHead
                match token with
                | Some value when value.Length > 0 -> Some(status, value)
                | _ -> None
        match parse "PASS " "PASS" with
        | Some value -> Some value
        | None -> parse "FAIL " "FAIL"
    let private tunitResults (output: string[]) : (string * string) list =
        output |> Array.choose parseTunitResult |> Array.toList
    let private harnessResults (output: string[]) : (string * string) list =
        output |> Array.choose parseHarnessResult |> Array.toList
    let private summaryFailed (output: string[]) : int option =
        let mutable value = None
        for raw in output do
            let line = DotNet.stripAnsi(raw).Trim()
            if line.StartsWith("failed:", ord) then
                match Int32.TryParse(line.Substring("failed:".Length).Trim()) with
                | true, parsed -> value <- Some parsed
                | _ -> ()
        value
    let private filterValue (command: string) : string option =
        let matched = Regex.Match(command, @"--treenode-filter(?:=|\s+)(?:""([^""]*)""|'([^']*)'|(\S+))")
        if not matched.Success then None
        elif matched.Groups.[1].Success then Some matched.Groups.[1].Value
        elif matched.Groups.[2].Success then Some matched.Groups.[2].Value
        else Some matched.Groups.[3].Value
    let private filterConfirmsClass (filter: string) (namespaceName: string) (className: string) : bool =
        let segments = filter.Split('/') |> Array.filter (fun segment -> segment.Length > 0)
        segments.Length >= 3 && segments.[0] = "*"
        && String.Equals(segments.[1], namespaceName, ord) && String.Equals(segments.[2], className, ord)
    let private stackFrameConfirms (output: string[]) (namespaceName: string) (className: string) (methodName: string) (display: string) : bool =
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
                    let line = DotNet.stripAnsi(raw).Trim()
                    if parseTunitResult raw <> None
                       || line.StartsWith("Test run summary", ord) || line.StartsWith("Exit code:", ord) then
                        keep <- false
                    else
                        if line.StartsWith(needle, ord) then found <- true
                        cursor <- cursor + 1
            | _ -> ()
            index <- index + 1
        found
    type private Cite =
        { Raw: string; Harness: string option; NamespaceName: string option; ClassName: string option
          MethodName: string option; Args: string option; Display: string option; Valid: bool }
    let private parseCite (raw: string) : Cite =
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
    let private splitCites (cell: string) : string list =
        let text = cell.Replace("`", "").Trim()
        if text.Length = 0 then [ "" ]
        else text.Split([| "; " |], StringSplitOptions.None) |> Array.map stripTicks |> Array.toList
    let private containsToken (cell: string) (token: string) : bool =
        if token.Length = 0 then false
        else
            let mutable index = cell.IndexOf(token, ord)
            let mutable found = false
            while index >= 0 && not found do
                let after = index + token.Length
                if after >= cell.Length || not (Char.IsDigit cell.[after]) then found <- true
                else index <- cell.IndexOf(token, index + 1, ord)
            found
    let private sizeProblem (log: ParsedLog) : string option =
        if log.Bytes.Length > 65536 then Some(sprintf "log is %d bytes (limit 65536)" log.Bytes.Length)
        elif log.Lines.Length > 600 then Some(sprintf "log has %d lines (limit 600)" log.Lines.Length)
        else
            let marker = Regex(@"^\[\.\.\. [1-9][0-9]* lines trimmed \.\.\.\]$")
            let markerLike (line: string) =
                let trimmed = line.Trim()
                trimmed.StartsWith("[...", ord) && trimmed.Contains("lines trimmed", ord)
            let mutable problem = None
            let mutable previousMarker = false
            for line in log.Output do
                if markerLike line then
                    if not (marker.IsMatch line) then
                        if problem.IsNone then problem <- Some(sprintf "malformed trim marker: %s" (line.Trim()))
                    elif previousMarker then
                        if problem.IsNone then problem <- Some "two trim markers are adjacent; a removed span must be exactly one marker line"
                    previousMarker <- true
                else previousMarker <- false
            problem
    let private resultSignature (text: string) : string =
        let selected = ResizeArray<string>()
        for raw in splitLines text do
            let line = DotNet.stripAnsi(raw).Trim()
            let isResult =
                line.StartsWith("passed ", ord) || line.StartsWith("failed ", ord) || line.StartsWith("skipped ", ord)
                || line.StartsWith("PASS ", ord) || line.StartsWith("FAIL ", ord)
            let isSummary =
                line.StartsWith("total:", ord) || line.StartsWith("failed:", ord) || line.StartsWith("succeeded:", ord)
                || line.StartsWith("skipped:", ord) || line.StartsWith("duration:", ord)
                || line.StartsWith("Test run summary", ord) || line.StartsWith("Test run completed", ord)
                || line.StartsWith("Exit code:", ord)
                || (line.Contains(" failed with ", ord) && line.Contains("error(s)", ord))
                || regex @"^[A-Z][A-Z0-9-]*(?:\([^)]*\))?: (PASS|FAIL|SKIP)\b" line
            if isResult || isSummary then
                if not (line.StartsWith("duration:", ord)) && not (regex @"^\[\.\.\. \d+ lines trimmed \.\.\.\]$" line) then
                    let withoutDurations =
                        Regex.Replace(line, @"\(\d+(?:\.\d+)?\s*(?:ms|s)(?:\s+\d+(?:\.\d+)?\s*(?:ms|s))?\)", "")
                    let withoutBrackets = Regex.Replace(withoutDurations, @"\[\d+(?:\.\d+)?\s*s\]", "")
                    selected.Add(withoutBrackets.Trim())
        String.Join("\n", selected)

    // ---- Goal lifecycle ----

    let private isStatusPunctuation (character: char) =
        character = '(' || character = ';' || character = ',' || character = '.'

    let private firstStatusWord (raw: string) : string =
        let trimmed = raw.Trim()
        if trimmed.Length = 0 then ""
        else
            let parts = trimmed.Split([| ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries)
            if parts.Length = 0 then ""
            else
                let mutable word = parts.[0]
                while word.Length > 0 && isStatusPunctuation word.[word.Length - 1] do
                    word <- word.Substring(0, word.Length - 1)
                word

    let private goalTableRows (root: string) : (string * string * int) list =
        let path = Path.Combine(root, "docs", "design.md")
        if not (File.Exists path) then []
        else
            let rows = ResizeArray<string * string * int>()
            for table in parseTables "docs/design.md" (File.ReadAllLines path) do
                let goalIndex = table.Header |> List.tryFindIndex (fun cell -> cell = "Goal")
                let statusIndex = table.Header |> List.tryFindIndex (fun cell -> cell = "Status")
                match goalIndex, statusIndex with
                | Some goalColumn, Some statusColumn ->
                    for lineNumber, cells in table.Rows do
                        if cells.Length > goalColumn && cells.Length > statusColumn then
                            let matched = Regex.Match(cells.[goalColumn], @"\(([^)]*\.md)\)")
                            if matched.Success then
                                rows.Add(Path.GetFileNameWithoutExtension(matched.Groups.[1].Value), cells.[statusColumn], lineNumber)
                | _ -> ()
            List.ofSeq rows

    let private goalFileStatus (root: string) (stem: string) : (int * string) option =
        let path = Path.Combine(root, "goals", stem + ".md")
        if not (File.Exists path) then None
        else
            File.ReadAllLines path
            |> Array.mapi (fun index line -> index + 1, line)
            |> Array.tryPick (fun (lineNumber, line) ->
                if line.StartsWith("Status: ", ord) then Some(lineNumber, line.Substring("Status: ".Length)) else None)

    let private lifecycleFindings (root: string) (headStems: string list) (mergedIds: string list) : EvidenceFinding list =
        let findings = ResizeArray<EvidenceFinding>()
        let tableMap = Dictionary<string, string * int>()
        for stem, status, line in goalTableRows root do tableMap.[stem] <- (status, line)
        let goalFiles =
            let directory = Path.Combine(root, "goals")
            if Directory.Exists directory then
                Directory.EnumerateFiles(directory, "*.md", SearchOption.TopDirectoryOnly)
                |> Seq.map (fun path -> Path.GetFileNameWithoutExtension path)
                |> Seq.sort
                |> Seq.toList
            else []
        let headSet = Set.ofList headStems
        let mergedSet = Set.ofList mergedIds
        let stems = Seq.concat [ tableMap.Keys |> Seq.map id; goalFiles; headStems ] |> Set.ofSeq

        let checkTypo (stem: string) (source: string) (path: string) (line: int) (word: string) =
            if word.ToLowerInvariant() = "done" && word <> "Done" then
                findings.Add(finding "MUT.lifecycle" path line (sprintf "goal %s %s status word '%s' is not exactly 'Done'" stem source word))

        for stem in stems do
            let tableEntry = match tableMap.TryGetValue stem with | true, value -> Some value | _ -> None
            let fileEntry = goalFileStatus root stem
            let tableWord = match tableEntry with Some(status, _) -> firstStatusWord status | None -> ""
            let fileWord = match fileEntry with Some(_, value) -> firstStatusWord value | None -> ""
            match tableEntry with Some(_, line) -> checkTypo stem "goal-table" "docs/design.md" line tableWord | None -> ()
            match fileEntry with Some(line, _) -> checkTypo stem "goal-file" ("goals/" + stem + ".md") line fileWord | None -> ()
            let tableDone = tableWord = "Done"
            let fileDone = fileWord = "Done"
            let frozen = headSet.Contains stem
            if not (tableDone = fileDone && fileDone = frozen) then
                let path, line =
                    match tableEntry with
                    | Some(_, rowLine) -> "docs/design.md", rowLine
                    | None ->
                        match fileEntry with
                        | Some(fileLine, _) -> "goals/" + stem + ".md", fileLine
                        | None -> FrozenRelative, 0
                findings.Add(finding "MUT.lifecycle" path line
                    (sprintf "goal %s disagrees: goal-table Done=%b, goal-file Done=%b, frozen=%b" stem tableDone fileDone frozen))
            let id = stemId stem
            if mergedSet.Contains id && not (tableDone && fileDone && frozen) then
                let path, line =
                    match tableEntry with
                    | Some(_, rowLine) -> "docs/design.md", rowLine
                    | None -> "goals/" + stem + ".md", 1
                findings.Add(finding "MUT.lifecycle" path line
                    (sprintf "goal %s is merged at the base but is not Done in goal-table, goal-file and frozen list" stem))
        List.ofSeq findings

    // ---- Scan ----

    let private mergeBaseIds (root: string) (baseInfo: BaseInfo) : string list =
        match baseInfo.MergeBase with
        | Some merge -> mergedGoalIdsAt root merge
        | None -> []

    let private scanCore (root: string) : EvidenceState =
        let findings = ResizeArray<EvidenceFinding>()
        let tableFindings, rows, canonicalTables, redRows = collectTables root
        findings.AddRange tableFindings
        let baseInfo = resolveBase root
        let frozenList, bootstrap = frozenFor root baseInfo
        let frozenSet = Set.ofList frozenList
        let headStems = headFrozenStems root
        let mergedIds = mergeBaseIds root baseInfo
        match baseInfo.EnvError with
        | Some message -> findings.Add(finding "MUT.base-unresolved" FrozenRelative 0 message)
        | None -> ()

        let cited = HashSet<string>(StringComparer.Ordinal)
        let logCache = Dictionary<string * LogKind, ParsedLog option>()
        let showCache = Dictionary<string * string, string[] option>()

        let loadLog (relativePath: string) (kind: LogKind) : ParsedLog option =
            match logCache.TryGetValue((relativePath, kind)) with
            | true, value -> value
            | _ ->
                let value = parseLog root relativePath kind
                logCache.[(relativePath, kind)] <- value
                value

        let gitShowLines (commit: string) (path: string) : string[] option =
            match showCache.TryGetValue((commit, path)) with
            | true, value -> value
            | _ ->
                let code, stdout, _ = gitRaw root [ "show"; commit + ":" + path ]
                let value = if code = 0 then Some(splitLines stdout) else None
                showCache.[(commit, path)] <- value
                value

        let isAncestor (commit: string) : bool =
            if not (isRepoRoot root) then false
            else
                let code, _, _ = gitRaw root [ "merge-base"; "--is-ancestor"; commit; "HEAD" ]
                code = 0

        let workingLine (path: string) (line: int) : string option =
            let fullPath = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))
            if not (File.Exists fullPath) then None
            else
                let lines = splitLines (File.ReadAllText fullPath)
                if line >= 1 && line <= lines.Length then Some lines.[line - 1] else None

        let add rule (path: string) (line: int) (message: string) =
            findings.Add(finding rule path line message)

        for row in rows do
            let result = stripTicks row.Result
            let redNotRun = isNotRunCell row.RedCell
            let greenNotRun = isNotRunCell row.GreenCell
            let resultRed = result = "red"
            let resultNotRun = result = "not run"

            if resultNotRun then
                if not (redNotRun && greenNotRun) then
                    add "MUT.not-run" row.EvidencePath row.Line "not run row must say 'not run' in both log cells"
            elif resultRed then
                if redNotRun || greenNotRun || (linkTarget row.RedCell).IsNone || (linkTarget row.GreenCell).IsNone then
                    add "MUT.not-run" row.EvidencePath row.Line "red row must cite both logs, not 'not run'"
            else
                add "MUT.not-run" row.EvidencePath row.Line "Result must be 'red' or 'not run'"
            if resultRed && not redNotRun && not greenNotRun then
                let idValid = logIdValid row.Id
                let resolveLogCell (kind: LogKind) (cell: string) : ParsedLog option =
                    match linkTarget cell with
                    | None ->
                        add "MUT.log-name" row.EvidencePath row.Line "log cell is empty or not a relative link"
                        None
                    | Some target ->
                        match resolveEvidenceLink root row.EvidencePath row.GoalStem target with
                        | None ->
                            add "MUT.log-name" row.EvidencePath row.Line (sprintf "log link '%s' escapes the repository" target)
                            None
                        | Some resolved ->
                            cited.Add resolved |> ignore
                            let expected = expectedLogPath row kind
                            let fullPath = Path.Combine(root, resolved.Replace('/', Path.DirectorySeparatorChar))
                            if not idValid || not (String.Equals(resolved, expected, ord)) then
                                add "MUT.log-name" row.EvidencePath row.Line (sprintf "log link '%s' must be '%s'" target expected)
                                None
                            elif not (File.Exists fullPath) then
                                add "MUT.log-missing" row.EvidencePath row.Line (sprintf "cited log '%s' does not exist" resolved)
                                None
                            else loadLog resolved kind
                let redLog = resolveLogCell Red row.RedCell
                let greenLog = resolveLogCell Green row.GreenCell
                let checkFormat (log: ParsedLog option) =
                    match log with
                    | Some parsed when not parsed.FormatErrors.IsEmpty ->
                        add "MUT.format" parsed.RelativePath 1 (String.Join("; ", parsed.FormatErrors))
                    | _ -> ()
                checkFormat redLog
                checkFormat greenLog
                for parsed in [ redLog; greenLog ] |> List.choose id do
                    match sizeProblem parsed with
                    | Some message -> add "MUT.size" parsed.RelativePath 0 message
                    | None -> ()

                match redLog with
                | Some parsed ->
                    match parsed.Spec with
                    | Some spec ->
                        let trimmed = spec.Trim()
                        let matches = Regex.Matches(trimmed, @"([^\s:]+):(\d+)")
                        let single = matches.Count = 1 && matches.[0].Value = trimmed
                        if not single then
                            add "MUT.single-change" parsed.RelativePath 3 "line 3 must name exactly one path:line"
                        match parsePathLineSpec trimmed with
                        | Some(path, line) ->
                            let segments = path.Split([| '/'; '\\' |])
                            let hasParent = segments |> Array.exists (fun segment -> segment = "..")
                            let prefixes = [ "src/"; "tools/"; "tests/"; ".harness/"; "bench/" ]
                            let allowedPrefix = prefixes |> List.exists (fun prefix -> path.StartsWith(prefix, ord))
                            let unsafePath =
                                path.Length = 0 || path.StartsWith("/", ord) || path.StartsWith("\\", ord)
                                || Path.IsPathRooted path || regex @"^[A-Za-z]:" path || hasParent || not allowedPrefix
                            if unsafePath then
                                add "MUT.single-change" parsed.RelativePath 3
                                    (sprintf "mutation path '%s' must be repo-relative under src/, tools/, tests/, .harness/ or bench/" path)
                            if single && not unsafePath then
                                match parsed.Old, parsed.New with
                                | Some oldLine, Some newLine when oldLine = newLine ->
                                    add "MUT.single-change" parsed.RelativePath 4 "mutation replaces a line with itself (old == new)"
                                | _ -> ()
                            if parsed.Output.Length >= 2 && parsed.Output.[0].StartsWith("- ", ord)
                               && parsed.Output.[1].StartsWith("+ ", ord) then
                                add "MUT.single-change" parsed.RelativePath 6 "only one -/+ line pair is allowed"
                            if not (containsToken row.Mutation (sprintf "%s:%d" path line)) then
                                add "MUT.mutation-cell" row.EvidencePath row.Line
                                    (sprintf "Mutation cell must contain '%s:%d'" path line)
                            if not (frozenSet.Contains row.GoalStem) then
                                match parsed.Commit, parsed.Old with
                                | Some commit, Some oldLine ->
                                    if isAncestor commit then
                                        match gitShowLines commit path with
                                        | None ->
                                            add "MUT.old-text" parsed.RelativePath 1 (sprintf "git show %s:%s failed" commit path)
                                        | Some lines ->
                                            let actual = if line >= 1 && line <= lines.Length then Some lines.[line - 1] else None
                                            match actual with
                                            | Some value when value = oldLine -> ()
                                            | Some value ->
                                                add "MUT.old-text" parsed.RelativePath 4
                                                    (sprintf "line %d of %s at %s is '%s', not the logged old line" line path commit value)
                                            | None ->
                                                add "MUT.old-text" parsed.RelativePath 4
                                                    (sprintf "line %d does not exist in %s at %s" line path commit)
                                    else
                                        match workingLine path line with
                                        | Some value when value = oldLine -> ()
                                        | Some value ->
                                            add "MUT.commit-unknown" parsed.RelativePath 1
                                                (sprintf "commit %s is not an ancestor of HEAD and HEAD line %d is '%s', not the logged old line" commit line value)
                                        | None ->
                                            add "MUT.commit-unknown" parsed.RelativePath 1
                                                (sprintf "commit %s is not an ancestor of HEAD and %s:%d does not exist at HEAD" commit path line)
                                | _ -> ()
                        | None ->
                            if single then
                                add "MUT.single-change" parsed.RelativePath 3 "line 3 does not name path:line"
                    | None -> ()
                | None -> ()

                match redLog, greenLog with
                | Some red, Some green ->
                    let commitMismatch =
                        match red.Commit, green.Commit with Some left, Some right -> left <> right | _ -> false
                    let commandMismatch =
                        match red.Command, green.Command with Some left, Some right -> left <> right | _ -> false
                    let specMismatch =
                        match red.Spec, green.Spec with Some left, Some right -> left.Trim() <> right.Trim() | _ -> false
                    if commitMismatch || commandMismatch || specMismatch then
                        add "MUT.header-mismatch" green.RelativePath 1 "green commit/command/restored must match the red log"
                | _ -> ()

                let cites = splitCites row.Test |> List.map parseCite
                for cite in cites do
                    if not cite.Valid then
                        add "MUT.test-name" row.EvidencePath row.Line (sprintf "cite '%s' does not match the test name grammar" cite.Raw)
                    else
                        match cite.Harness with
                        | Some caseName ->
                            match redLog with
                            | Some red ->
                                let failed = harnessResults red.Output |> List.exists (fun (status, name) -> status = "FAIL" && name = caseName)
                                if not failed then
                                    add "MUT.red-not-failed" red.RelativePath 0 (sprintf "no 'FAIL %s' line in the red log" caseName)
                            | None -> ()
                            match greenLog with
                            | Some green ->
                                let passed = harnessResults green.Output |> List.exists (fun (status, name) -> status = "PASS" && name = caseName)
                                if not passed then
                                    add "MUT.green-not-passed" green.RelativePath 0 (sprintf "no 'PASS %s' line in the green log" caseName)
                            | None -> ()
                        | None ->
                            let namespaceName = Option.defaultValue "" cite.NamespaceName
                            let className = Option.defaultValue "" cite.ClassName
                            let methodName = Option.defaultValue "" cite.MethodName
                            let display = Option.defaultValue methodName cite.Display
                            match redLog with
                            | Some red ->
                                let results = tunitResults red.Output
                                if cite.Args.IsNone then
                                    let parameterized = results |> List.exists (fun (_, name) -> name.StartsWith(methodName + "(", ord))
                                    if parameterized then
                                        add "MUT.test-name" row.EvidencePath row.Line (sprintf "cite '%s' omits args for a parameterized test" cite.Raw)
                                match cite.Args with
                                | Some _ ->
                                    if not (results |> List.exists (fun (_, name) -> name = display)) then
                                        add "MUT.test-name" row.EvidencePath row.Line
                                            (sprintf "cite args '%s' do not match any display name in the red log" display)
                                | None -> ()
                                let confirmed =
                                    (match red.Command with
                                     | Some command ->
                                         match filterValue command with
                                         | Some filter -> filterConfirmsClass filter namespaceName className
                                         | None -> false
                                     | None -> false)
                                    || stackFrameConfirms red.Output namespaceName className methodName display
                                if not confirmed then
                                    add "MUT.test-name" row.EvidencePath row.Line
                                        (sprintf "class %s.%s is not confirmed by the filter or a stack frame" namespaceName className)
                                let failed = results |> List.exists (fun (status, name) -> status = "failed" && name = display)
                                if not failed then
                                    add "MUT.red-not-failed" red.RelativePath 0 (sprintf "no 'failed %s' line in the red log" display)
                            | None -> ()
                            match greenLog with
                            | Some green ->
                                let passed = tunitResults green.Output |> List.exists (fun (status, name) -> status = "passed" && name = display)
                                if not passed then
                                    add "MUT.green-not-passed" green.RelativePath 0 (sprintf "no 'passed %s' line in the green log" display)
                            | None -> ()

                match redLog with
                | Some red ->
                    match summaryFailed red.Output with
                    | Some 0 -> add "MUT.red-not-failed" red.RelativePath 0 "red summary shows failed: 0"
                    | _ -> ()
                | None -> ()
                match greenLog with
                | Some green ->
                    match summaryFailed green.Output with
                    | Some failed when failed > 0 -> add "MUT.green-not-passed" green.RelativePath 0 (sprintf "green summary shows failed: %d" failed)
                    | _ -> ()
                | None -> ()

        // Orphan logs under docs/evidence/*/mutations/.
        let legacy = legacyFiles root
        let evidenceRoot = Path.Combine(root, EvidenceDirectory.Replace('/', Path.DirectorySeparatorChar))
        if Directory.Exists evidenceRoot then
            for file in Directory.EnumerateFiles(evidenceRoot, "*", SearchOption.AllDirectories) |> Seq.sort do
                let relative = Path.GetRelativePath(root, file).Replace('\\', '/')
                let parts = relative.Split('/')
                if parts.Length >= 4 && parts.[parts.Length - 2] = "mutations" then
                    let goalDirectory = parts.[2]
                    let legacyKey = goalDirectory + ".md"
                    if not (legacy.Contains legacyKey) && not (cited.Contains relative) then
                        add "MUT.orphan-log" relative 0 "log file is not cited by any mutation-proof row"

        // Duplicate red-log outputs across docs/evidence.
        let redLogs =
            if not (Directory.Exists evidenceRoot) then []
            else
                Directory.EnumerateFiles(evidenceRoot, "*.red.txt", SearchOption.AllDirectories)
                |> Seq.filter (fun path ->
                    let relative = Path.GetRelativePath(root, path).Replace('\\', '/')
                    let parts = relative.Split('/')
                    parts.Length < 4 || not (legacy.Contains(parts.[2] + ".md")))
                |> Seq.map (fun path ->
                    let relative = Path.GetRelativePath(root, path).Replace('\\', '/')
                    let bytes = File.ReadAllBytes path
                    let text = Encoding.UTF8.GetString bytes
                    let name = Path.GetFileName path
                    let id = name.Substring(0, name.Length - ".red.txt".Length)
                    relative, id, bytes, resultSignature text)
                |> Seq.sortBy (fun (relative, _, _, _) -> relative)
                |> Seq.toList

        let groups = Dictionary<string, ResizeArray<string * string * byte[]>>()
        for relative, id, bytes, signature in redLogs do
            match groups.TryGetValue signature with
            | false, _ ->
                let list = ResizeArray<string * string * byte[]>()
                list.Add(relative, id, bytes)
                groups.[signature] <- list
            | true, list ->
                let mutable duplicateOf = None
                for previousPath, previousId, previousBytes in list do
                    if duplicateOf.IsNone && previousId <> id then
                        let kind = if previousBytes = bytes then "byte-identical to" else "same result/summary signature as"
                        duplicateOf <- Some(sprintf "%s %s" kind previousPath)
                match duplicateOf with
                | Some message -> add "MUT.duplicate-output" relative 0 message
                | None -> ()
                list.Add(relative, id, bytes)

        findings.AddRange(lifecycleFindings root headStems mergedIds)
        let sorted = findings |> Seq.sortBy (fun item -> item.Path, item.Line, item.Rule) |> Seq.toList
        { Base = baseInfo; Frozen = frozenList; Bootstrap = bootstrap; HeadFrozen = headStems; MergedIds = mergedIds
          Warnings = []; CanonicalTables = canonicalTables; RedRows = redRows; Findings = sorted }

    let scan (root: string) : EvidenceFinding list = (scanCore root).Findings

    let summary (root: string) : string =
        let baseInfo = resolveBase root
        let headStems = headFrozenStems root
        let warnings = warningsFor root baseInfo headStems
        let _, _, canonicalTables, redRows = collectTables root
        let basePart =
            match baseInfo.MergeBase with
            | Some merge ->
                let referencePart =
                    match baseInfo.BaseCommit with
                    | Some commit when commit <> merge -> sprintf ", ref %s" commit
                    | _ -> ""
                sprintf "evidence base %s (source %s%s)" merge baseInfo.Source referencePart
            | None ->
                match baseInfo.EnvError with
                | Some message -> sprintf "evidence base unresolved: %s" message
                | None -> "WARN evidence base unresolved; nothing frozen"
        let parts =
            [ basePart; sprintf "%d canonical table(s)" canonicalTables; sprintf "%d red row(s)" redRows ] @ warnings
        String.Join("; ", parts)
