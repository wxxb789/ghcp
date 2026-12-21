namespace Ghcp.Harness

module EvidenceGuard =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Text.RegularExpressions

    open EvidenceLog
    open EvidenceLifecycle

    type EvidenceState =
        { Base: BaseInfo
          Notes: string list
          FallbackRows: int
          CanonicalTables: int
          RedRows: int
          Findings: EvidenceFinding list }

    // ---- Markdown tables and rows ----
    type private MarkdownTable =
        { HeaderLine: int; Section: string; SectionLine: int; Header: string list; Rows: (int * string list) list }
    type private Row =
        { GoalStem: string; EvidencePath: string; Line: int; Id: string; Mutation: string
          Test: string; RedCell: string; GreenCell: string; Result: string }
    let private splitCells (line: string) : string list =
        let trimmed = line.Trim()
        let trimmed = if trimmed.StartsWith("|", ord) then trimmed.Substring(1) else trimmed
        let trimmed = if trimmed.EndsWith("|", ord) then trimmed.Substring(0, trimmed.Length - 1) else trimmed
        Regex.Split(trimmed, @"(?<!\\)\|") |> Array.map (fun cell -> cell.Trim()) |> Array.toList
    let private isSeparatorCells (cells: string list) : bool =
        not cells.IsEmpty && cells |> List.forall (fun cell -> regex @"^:?-{3,}:?$" (cell.Trim()))
    let private isTableStart (line: string) (next: string) : bool =
        line.Contains("|") && next.Contains("|") && line.Trim().Length > 0
        && not (isSeparatorCells (splitCells line)) && isSeparatorCells (splitCells next)
        && (splitCells line).Length = (splitCells next).Length
    let private parseTables (lines: string[]) : MarkdownTable list =
        let tables = ResizeArray<MarkdownTable>()
        let mutable section = ""
        let mutable sectionLine = 0
        let mutable index = 0
        while index < lines.Length do
            let line = lines.[index]
            let trimmed = line.Trim()
            if trimmed.StartsWith("#", ord) then
                section <- trimmed
                sectionLine <- index + 1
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
                tables.Add { HeaderLine = index + 1; Section = section; SectionLine = sectionLine; Header = header; Rows = List.ofSeq rows }
                index <- cursor
            else index <- index + 1
        List.ofSeq tables
    let private goalTableRows (root: string) : (string * string * int) list =
        let path = Path.Combine(root, "docs", "design.md")
        if not (File.Exists path) then []
        else
            let rows = ResizeArray<string * string * int>()
            for table in parseTables (File.ReadAllLines path) do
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
    let private canonicalHeader = [ "Id"; "Mutation"; "Test"; "Red log"; "Green log"; "Result" ]
    let private goalStemOfEvidence (relativePath: string) : string = Path.GetFileNameWithoutExtension relativePath
    let private logLink = Regex(@"!?\[[^\]]*\]\(\s*<?(?<target>[^)>\s]+)>?(?:\s+[""'][^)]*[""'])?\s*\)")
    let private sharedResult = Regex(@"^red; shared-signature: ([A-Za-z0-9][A-Za-z0-9._-]{0,39})$")
    let private isRed result = result = "red" || sharedResult.IsMatch result
    let private checkStrayLinks add line text =
        let targets =
            seq {
                for m in logLink.Matches text do yield m.Groups.["target"].Value
                for m in Regex.Matches(text, @"<((?:https?://)[^<>\s]+)>|^\s*\[[^\]]+\]:\s*<?([^<>\s]+)>?") do
                    yield (if m.Groups.[1].Success then m.Groups.[1].Value else m.Groups.[2].Value)
            }
        for target in targets do
            if target.EndsWith(".red.txt", ord) || target.EndsWith(".green.txt", ord)
               || target.Contains("/mutations/", ord) then
                add line (sprintf "log link '%s' is outside canonical log cells" target)

    let private collectTables (root: string) (legacy: Set<string>) =
        let findings = ResizeArray<EvidenceFinding>()
        let rows = ResizeArray<Row>()
        let mutable canonicalTables = 0
        let mutable redRows = 0
        for relativePath in markdownFiles root do
            let fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar))
            let isLegacy = legacy.Contains(evidenceKey relativePath)
            let lines = File.ReadAllLines fullPath
            let allowedRows = Dictionary<int, string list>()
            let canonicalSections = HashSet<int>()
            let add line message = findings.Add(finding "MUT.noncanonical-table" relativePath line message)
            for table in parseTables lines do
                let canonical = table.Header = canonicalHeader
                let hasMutationHeader = table.Header |> List.exists (fun cell -> cell.Contains("Mutation", ord))
                if canonical then
                    canonicalTables <- canonicalTables + 1
                    if isLegacy then
                        findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine "listed legacy evidence file contains a canonical mutation table")
                    else
                        if table.Section <> "## Mutation proofs" then
                            findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine "canonical mutation table must sit under '## Mutation proofs'")
                        else canonicalSections.Add table.SectionLine |> ignore
                        let stem = goalStemOfEvidence relativePath
                        for lineNumber, cells in table.Rows do
                            if cells.Length <> 6 then
                                findings.Add(finding "MUT.format" relativePath lineNumber "mutation table row must have 6 cells")
                            else
                                if table.Section = "## Mutation proofs" then allowedRows.[lineNumber] <- cells
                                let row =
                                    { GoalStem = stem; EvidencePath = relativePath; Line = lineNumber; Id = stripTicks cells.[0]
                                      Mutation = cells.[1]; Test = cells.[2]; RedCell = cells.[3]; GreenCell = cells.[4]
                                      Result = stripTicks cells.[5] }
                                if isRed row.Result then redRows <- redRows + 1
                                rows.Add row
                elif hasMutationHeader && not isLegacy then
                    findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine
                        (sprintf "mutation table header is not canonical: %s" (String.concat " | " table.Header)))
            if not isLegacy then
                for index in 0 .. lines.Length - 1 do
                    let line = index + 1
                    let raw = lines.[index]
                    if raw.Trim() = "## Mutation proofs" && not (canonicalSections.Contains line) then
                        add line "Mutation proofs heading has no canonical table"
                    match allowedRows.TryGetValue line with
                    | true, cells ->
                        for column in [ 0; 1; 2; 5 ] do checkStrayLinks add line cells.[column]
                    | _ -> checkStrayLinks add line raw
        List.ofSeq findings, List.ofSeq rows, canonicalTables, redRows
    let private isNotRunCell (cell: string) : bool = String.Equals(stripTicks cell, "not run", ord)
    let private linkTarget cell =
        let matched = logLink.Match cell
        if matched.Success && matched.Index = 0 && matched.Length = cell.Length && not (cell.StartsWith("!", ord)) then
            Some matched.Groups.["target"].Value
        else None
    let private expectedLogPath (row: Row) (kind: LogKind) : string =
        let suffix = if kind = Red then ".red.txt" else ".green.txt"
        row.GoalStem + "/mutations/" + row.Id + suffix
    let private logIdValid (id: string) : bool = regex @"^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$" id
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
    let private scanCore (root: string) : EvidenceState =
        let findings = ResizeArray<EvidenceFinding>()
        let baseInfo = resolveBase root
        let frozenList, _ = frozenFor root baseInfo
        let frozenSet = Set.ofList frozenList
        let headStems = headFrozenStems root
        let mergedIds = mergeBaseIds root baseInfo
        let legacy, legacyFindings = legacyFor root baseInfo mergedIds
        let tableFindings, rows, canonicalTables, redRows = collectTables root legacy
        findings.AddRange legacyFindings
        findings.AddRange tableFindings
        match baseInfo.EnvError with
        | Some message -> findings.Add(finding "MUT.base-unresolved" FrozenRelative 0 message)
        | None -> ()

        let cited = HashSet<string>(StringComparer.Ordinal)
        let logCache = Dictionary<string * LogKind, ParsedLog option>()
        let showCache = Dictionary<string * string, string[] option>()
        let notes = ResizeArray<string>()
        let mutable fallbackRows = 0
        let cleanRows = Dictionary<string, ResizeArray<Row>>()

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
                let code, stdout, _ = gitRaw root [ "show"; "--end-of-options"; commit + ":" + path ]
                let value = if code = 0 then Some(splitLines stdout) else None
                showCache.[(commit, path)] <- value
                value

        let isAncestor (commit: string) : bool =
            if not (isRepoRoot root) then false
            else
                let code, _, _ = gitRaw root [ "merge-base"; "--is-ancestor"; "--end-of-options"; commit; "HEAD" ]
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
            let resultRed = isRed result
            let before = findings.Count
            let resultNotRun = result = "not run"

            if resultNotRun then
                if not (redNotRun && greenNotRun) then
                    add "MUT.not-run" row.EvidencePath row.Line "not run row must say 'not run' in both log cells"
            elif resultRed then
                if redNotRun || greenNotRun || row.RedCell = "" || row.GreenCell = "" then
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
                        let expected = expectedLogPath row kind
                        if not idValid || target <> expected || row.EvidencePath <> EvidenceDirectory + "/" + row.GoalStem + ".md" then
                            add "MUT.log-name" row.EvidencePath row.Line (sprintf "log link '%s' must be '%s' relative to docs/evidence" target expected)
                            None
                        else
                            let resolved = EvidenceDirectory + "/" + target
                            cited.Add resolved |> ignore
                            match loadLog resolved kind with
                            | Some log -> Some log
                            | None ->
                                add "MUT.log-missing" row.EvidencePath row.Line (sprintf "cited log '%s' does not exist" resolved)
                                None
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
                            if not unsafePath && not (frozenSet.Contains row.GoalStem) then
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
                                        let headLine =
                                            if isRepoRoot root then
                                                gitShowLines "HEAD" path
                                                |> Option.bind (fun lines -> Array.tryItem (line - 1) lines)
                                            else workingLine path line
                                        match headLine with
                                        | Some value when value = oldLine -> fallbackRows <- fallbackRows + 1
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
                                let failed = harnessResults red.Output |> hasOnlyStatus "FAIL" caseName
                                if not failed then
                                    add "MUT.red-not-failed" red.RelativePath 0 (sprintf "no 'FAIL %s' line in the red log" caseName)
                            | None -> ()
                            match greenLog with
                            | Some green ->
                                let passed = harnessResults green.Output |> hasOnlyStatus "PASS" caseName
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
                                let failed = hasOnlyStatus "failed" display results
                                if not failed then
                                    add "MUT.red-not-failed" red.RelativePath 0 (sprintf "no 'failed %s' line in the red log" display)
                            | None -> ()
                            match greenLog with
                            | Some green ->
                                let passed = tunitResults green.Output |> hasOnlyStatus "passed" display
                                if not passed then
                                    add "MUT.green-not-passed" green.RelativePath 0 (sprintf "no 'passed %s' line in the green log" display)
                            | None -> ()

                match redLog with
                | Some red when red.FormatErrors.IsEmpty ->
                    match summaryProblem red.Output (Option.defaultValue "" red.Command) Red with
                    | Some message -> add "MUT.red-not-failed" red.RelativePath 0 message
                    | _ -> ()
                | _ -> ()
                match greenLog with
                | Some green when green.FormatErrors.IsEmpty ->
                    match summaryProblem green.Output (Option.defaultValue "" green.Command) Green with
                    | Some message -> add "MUT.green-not-passed" green.RelativePath 0 message
                    | _ -> ()
                | _ -> ()

                match redLog, greenLog with
                | Some red, Some green when findings.Count = before &&
                    not (tableFindings |> List.exists (fun item ->
                        item.Path = row.EvidencePath || item.Path = red.RelativePath || item.Path = green.RelativePath)) ->
                    match cleanRows.TryGetValue red.RelativePath with
                    | true, owners -> owners.Add row
                    | false, _ -> cleanRows.[red.RelativePath] <- ResizeArray([ row ])
                | _ -> ()

        // Orphan logs under docs/evidence/*/mutations/.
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

        let redLogs =
            if not (Directory.Exists evidenceRoot) then []
            else
                Directory.EnumerateFiles(evidenceRoot, "*.red.txt", SearchOption.AllDirectories)
                |> Seq.map (fun path -> Path.GetRelativePath(root, path).Replace('\\', '/'))
                |> Seq.filter (fun path ->
                    let parts = path.Split('/')
                    parts.Length < 4 || not (legacy.Contains(parts.[2] + ".md")))
                |> Seq.sort
                |> Seq.choose (fun path -> loadLog path Red)
                |> Seq.toList
        let logId (log: ParsedLog) =
            let name = Path.GetFileName log.RelativePath
            name.Substring(0, name.Length - ".red.txt".Length)
        let distinct values = Set.count (Set.ofList values) = List.length values
        let owner (log: ParsedLog) =
            match cleanRows.TryGetValue log.RelativePath with
            | true, rows when rows.Count = 1 -> Some rows.[0]
            | _ -> None
        let admissible logs ids =
            let owners = logs |> List.map owner
            let rows = owners |> List.choose id
            rows.Length = logs.Length
            && (rows |> List.map (fun row -> row.EvidencePath) |> Set.ofList |> Set.count) = 1
            && distinct (logs |> List.map (fun log -> Option.bind parsePathLineSpec log.Spec))
            && distinct (logs |> List.map (fun log -> log.Old, log.New))
            && List.forall2 (fun (log: ParsedLog) row ->
                let annotation = sharedResult.Match row.Result
                annotation.Success && annotation.Groups.[1].Value <> row.Id
                && List.contains annotation.Groups.[1].Value ids
                && (match splitCites row.Test |> List.map parseCite, failedResults log.Output with
                    | [ cite ], [ ("FAIL", name) ] -> cite.Harness = Some name
                    | [ cite ], [ ("failed", name) ] -> cite.Display = Some name && summaryFailed log.Output = Some 1
                    | _ -> false)) logs rows
        for _, logs in redLogs |> List.groupBy (fun log -> resultSignature log.Output) do
            let ids = logs |> List.map logId |> List.distinct
            if ids.Length > 1 then
                if admissible logs ids then notes.Add(sprintf "INFO shared-signature %s" (String.concat ", " ids))
                else
                    for log in logs do
                        add "MUT.duplicate-output" log.RelativePath 0
                            (sprintf "same red signature as another id in [%s]" (String.concat ", " ids))
            else
                for log in logs do
                    match owner log with
                    | Some row when sharedResult.IsMatch row.Result ->
                        add "MUT.duplicate-output" log.RelativePath 0 "shared-signature does not name a colliding log"
                    | _ -> ()
        findings.AddRange(lifecycleFindings root (goalTableRows root) headStems mergedIds)
        let sorted = findings |> Seq.sortBy (fun item -> item.Path, item.Line, item.Rule) |> Seq.toList
        { Base = baseInfo; Notes = List.ofSeq notes @ warningsFor root baseInfo headStems
          FallbackRows = fallbackRows; CanonicalTables = canonicalTables; RedRows = redRows; Findings = sorted }

    let scan (root: string) : EvidenceFinding list = (scanCore root).Findings

    let summary (root: string) : string =
        let state = scanCore root
        let baseInfo = state.Base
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
            [ basePart; sprintf "%d canonical table(s)" state.CanonicalTables; sprintf "%d red row(s)" state.RedRows
              sprintf "INFO %d rows accepted via HEAD-line fallback" state.FallbackRows ] @ state.Notes
        String.Join("; ", parts)
