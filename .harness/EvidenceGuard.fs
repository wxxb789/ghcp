namespace Ghcp.Harness

module EvidenceGuard =

    open System
    open System.Collections.Generic
    open System.IO

    open EvidenceResults
    open EvidenceLifecycle

    type EvidenceState =
        { Base: BaseInfo
          Notes: string list
          FallbackRows: int
          CanonicalTables: int
          RedRows: int
          Findings: EvidenceFinding list }

    type private Row =
        { GoalStem: string
          EvidencePath: string
          Line: int
          Id: string
          Mutation: string
          MutationCodes: string list
          Test: string
          RedCell: MdCell
          GreenCell: MdCell
          Result: string }

    type private LogData =
        | TrxData of TestTrx.TrxSummary
        | HarnessData of HarnessCase list

    let private canonicalHeader = [ "Id"; "Mutation"; "Test"; "Red log"; "Green log"; "Result" ]

    let private sharedPrefix = "red; shared-signature: "

    /// A `shared-signature` result cell names one of the table's own mutation ids exactly; the cell is compared
    /// whole for each known id, so nothing is split out of it.
    let private sharedTarget (ids: Set<string>) (result: string) : string option =
        if String.Equals(result, "red", StringComparison.Ordinal) then None
        else ids |> Set.toList |> List.tryFind (fun id -> String.Equals(result, sharedPrefix + id, StringComparison.Ordinal))

    let private isRedResult (ids: Set<string>) (result: string) : bool =
        String.Equals(result, "red", StringComparison.Ordinal)
        || (sharedTarget ids result).IsSome

    let private hasPathSegment (segment: string) (url: string) : bool =
        let rec climb (current: string) =
            if String.IsNullOrEmpty current then false
            else
                let name = Path.GetFileName current
                if String.Equals(name, segment, StringComparison.Ordinal) then true
                else
                    let parent = Path.GetDirectoryName current
                    if String.IsNullOrEmpty parent || String.Equals(parent, current, StringComparison.Ordinal) then false
                    else climb parent
        climb url

    let private isMutationLogTarget (url: string) : bool =
        let fileName = Path.GetFileName url
        let stemExtension = Path.GetExtension(Path.GetFileNameWithoutExtension fileName)
        hasPathSegment "mutations" url
        || String.Equals(stemExtension, ".red", StringComparison.Ordinal)
        || String.Equals(stemExtension, ".green", StringComparison.Ordinal)

    let private tableSectionIsMutationProofs (table: MdTable) : bool =
        table.SectionLevel = 2 && table.Section = "Mutation proofs"

    let private collectTables
        (evidenceDocs: (string * MdFile) list)
        (legacy: Set<string>)
        : EvidenceFinding list * Row list * int =
        let findings = ResizeArray<EvidenceFinding>()
        let rows = ResizeArray<Row>()
        let mutable canonicalTables = 0

        for relativePath, file in evidenceDocs do
            let isLegacy = legacy.Contains(Path.GetFileName relativePath)
            let add line message = findings.Add(finding "MUT.noncanonical-table" relativePath line message)
            let canonicalSections = HashSet<int>()
            // Row lines are per file: a canonical row in one file never admits a log link in another.
            let allowedRows = HashSet<int>()

            for table in file.Tables do
                let canonical = table.Header = canonicalHeader
                let hasMutationHeader =
                    table.Header |> List.exists (fun cell -> cell = "Mutation" || cell = "Mutation (log)")

                if canonical then
                    canonicalTables <- canonicalTables + 1

                    if isLegacy then
                        findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine
                            "listed legacy evidence file contains a canonical mutation table")
                    else
                        if not (tableSectionIsMutationProofs table) then
                            findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine
                                "canonical mutation table must sit under '## Mutation proofs'")
                        else
                            canonicalSections.Add table.SectionLine |> ignore

                        for row in table.Rows do
                            if row.Cells.Length <> 6 then
                                findings.Add(finding "MUT.format" relativePath row.Line
                                    "mutation table row must have 6 cells")
                            else
                                if tableSectionIsMutationProofs table then
                                    allowedRows.Add row.Line |> ignore

                                let cells = row.Cells |> List.map (fun cell -> cell.Text)
                                let cellArray = List.toArray row.Cells

                                let rowRecord =
                                    { GoalStem = Path.GetFileNameWithoutExtension relativePath
                                      EvidencePath = relativePath
                                      Line = row.Line
                                      Id = cells.[0]
                                      Mutation = cells.[1]
                                      MutationCodes = cellArray.[1].Codes
                                      Test = cells.[2]
                                      RedCell = cellArray.[3]
                                      GreenCell = cellArray.[4]
                                      Result = cells.[5] }

                                rows.Add rowRecord

                elif hasMutationHeader && not isLegacy then
                    findings.Add(finding "MUT.noncanonical-table" relativePath table.HeaderLine
                        (sprintf "mutation table header is not canonical: %s" (String.concat " | " table.Header)))

            if not isLegacy then
                for heading in file.Headings do
                    if heading.Level = 2 && heading.Text = "Mutation proofs" && not (canonicalSections.Contains heading.Line) then
                        add heading.Line "Mutation proofs heading has no canonical table"

                for link in file.Links do
                    if isMutationLogTarget link.Url then
                        let allowed =
                            (link.Column = 3 || link.Column = 4)
                            && link.RowLine > 0
                            && allowedRows.Contains link.RowLine

                        if not allowed then
                            add link.Line (sprintf "log link '%s' is outside canonical log cells" link.Url)

        List.ofSeq findings, List.ofSeq rows, canonicalTables

    /// The log kind follows the cell's own link extension: `.json` is a harness case log, `.trx` a TUnit log.
    /// When the red link carries a trailing `#anchor` or non-log extension, fall back to the green link so a bad
    /// red link still reports `MUT.log-name` against the row's log kind without splitting `Test`.
    let private citeKind (row: Row) : string =
        let isJson (link: string) = String.Equals(Path.GetExtension link, ".json", StringComparison.Ordinal)

        if List.exists isJson row.RedCell.Links || List.exists isJson row.GreenCell.Links then
            "harness"
        else
            "trx"

    /// One cite matches one log entry exactly: `harness:<case>` for harness JSON, the TRX full name otherwise.
    let private citeMatches (kind: string) (cite: string) (name: string) : bool =
        if kind = "harness" then String.Equals(cite, "harness:" + name, StringComparison.Ordinal)
        else String.Equals(cite, name, StringComparison.Ordinal)

    let private logSuffix (kind: string) (color: string) =
        if kind = "harness" then "." + color + ".json" else "." + color + ".trx"

    let private expectedLogRelative (row: Row) (kind: string) (color: string) =
        row.GoalStem + "/mutations/" + row.Id + logSuffix kind color

    let private isLogIdValid (id: string) : bool =
        not (String.IsNullOrWhiteSpace id)
        && id.Length <= 40
        && String.Equals(Path.GetFileName id, id, StringComparison.Ordinal)
        && id <> "."
        && id <> ".."

    let private loadLog (path: string) (kind: string) : Result<LogData, string> =
        if kind = "harness" then
            readHarnessLog path |> Result.map HarnessData
        else
            TestTrx.read path |> Result.map TrxData

    let private logSignature (data: LogData) : string =
        match data with
        | TrxData summary -> TestTrx.signature summary
        | HarnessData cases -> harnessSignature cases

    let private logSize (path: string) : int64 =
        if File.Exists path then FileInfo(path).Length else 0L

    let private checkSize (fullPath: string) (add: string -> int -> string -> unit) =
        let size = logSize fullPath

        if size > 262144L then
            add "MUT.size" 0 (sprintf "log is %d bytes (limit 262144)" size)

    let private resolveLogCell
        (row: Row)
        (kind: string)
        (color: string)
        (cell: MdCell)
        (add: string -> string -> int -> string -> unit)
        (cited: HashSet<string>)
        : string option =
        let expected = expectedLogRelative row kind color

        match cell.Links with
        | [ target ] when target = expected && isLogIdValid row.Id && row.EvidencePath = EvidenceDirectory + "/" + row.GoalStem + ".md" ->
            let resolved = EvidenceDirectory + "/" + target
            cited.Add resolved |> ignore
            Some resolved
        | _ ->
            add "MUT.log-name" row.EvidencePath row.Line
                (sprintf "log link must be '%s' relative to docs/evidence" expected)
            None

    let private isAncestor (root: string) (commit: string) : bool =
        if not (isRepoRoot root) then false
        else
            let code, _, _ = gitRaw root [ "merge-base"; "--is-ancestor"; "--end-of-options"; commit; "HEAD" ]
            code = 0

    /// True when line `line` of `path` at `commit` is exactly `expected`. `git blame --porcelain -L n,n` prints
    /// the one line as data (a TAB-prefixed content line), so the whole line is compared instead of split out.
    let private blameLineIs (root: string) (commit: string) (path: string) (line: int) (expected: string) : bool =
        if line < 1 then false
        else
            let result =
                Proc.runCaptureIn root "git" [ "blame"; "--porcelain"; "-L"; sprintf "%d,%d" line line; commit; "--"; path ]

            result.ExitCode = 0
            && (Output.nonEmptyLines result.Stdout |> Array.contains ("\t" + expected))

    /// Scratch fixtures are not git repositories; compare the physical line via `SequenceReader<byte>`.
    let private stripTrailingCr (bytes: ReadOnlySpan<byte>) : ReadOnlySpan<byte> =
        let mutable lineReader = System.Buffers.SequenceReader<byte>(System.Buffers.ReadOnlySequence<byte>(bytes.ToArray()))
        if lineReader.Length > 0L then
            lineReader.Advance(lineReader.Length - 1L)
            if lineReader.IsNext(13uy, false) then bytes.Slice(0, bytes.Length - 1)
            else bytes
        else bytes

    let private workingLineIs (root: string) (path: string) (line: int) (expected: string) : bool =
        let fullPath = Path.Combine(root, path)

        if line < 1 || not (File.Exists fullPath) then false
        else
            let raw = File.ReadAllBytes fullPath
            let mutable reader = System.Buffers.SequenceReader<byte>(System.Buffers.ReadOnlySequence<byte>(raw))
            let mutable current = 1
            let mutable span = ReadOnlySpan<byte>()
            let mutable matched = false

            while current <= line && reader.TryReadTo(&span, 10uy, true) do
                if current = line then
                    matched <- String.Equals(System.Text.Encoding.UTF8.GetString(stripTrailingCr span), expected, StringComparison.Ordinal)
                current <- current + 1

            if not matched && current = line && not reader.End then
                matched <- String.Equals(System.Text.Encoding.UTF8.GetString(stripTrailingCr reader.UnreadSpan), expected, StringComparison.Ordinal)

            matched

    let private shaMatches (actual: string option) (expected: string) : bool =
        match actual with
        | Some value -> String.Equals(value, expected, StringComparison.OrdinalIgnoreCase)
        | None -> false

    /// The v1 manifest is read once per scan: the row checks also need it to tell a frozen v1 row (`.txt` logs)
    /// from a frozen v2 row (descriptor plus `.json`/`.trx` logs).
    let private readManifestState (root: string) : Map<string, string> * string option * string option =
        let manifestFull = Path.Combine(root, manifestPath)

        if not (File.Exists manifestFull) then Map.empty, None, None
        else
            let text = File.ReadAllText manifestFull

            match readManifest manifestFull with
            | Ok value -> value, None, Some text
            | Error message -> Map.empty, Some message, Some text

    /// HEAD bytes of every manifested path, read as raw bytes through one `git cat-file --batch` process, so an
    /// invalid or truncated UTF-8 encoding can never change the digest the manifest pins.
    let private headBlobDigests (root: string) (paths: string list) : IDictionary<string, string> =
        if paths.IsEmpty || not (isRepoRoot root) then dict []
        else Proc.gitBlobSha256 root (paths |> List.map (fun path -> "HEAD:" + path)) |> dict

    let rec private manifestFindings
        (root: string)
        (baseInfo: BaseInfo)
        (evidenceFiles: string list)
        (manifest: Map<string, string>)
        (manifestError: string option)
        (manifestText: string option)
        : EvidenceFinding list =
        let findings = ResizeArray<EvidenceFinding>()

        let baseManifest =
            match baseInfo.MergeBase with
            | Some merge ->
                let code, stdout, _ = gitRaw root [ "show"; "--end-of-options"; merge + ":" + manifestPath ]
                if code = 0 then Some stdout else None
            | None -> None

        let add line message = findings.Add(finding "MUT.v1-manifest" manifestPath line message)

        match manifestError with
        | Some message -> add 0 (sprintf "v1 manifest is invalid: %s" message)
        | None -> ()

        match baseManifest with
        | Some baseText ->
            match manifestText with
            | None -> add 0 "v1 manifest is missing but exists at the evidence base"
            | Some text when not (String.Equals(text, baseText, StringComparison.Ordinal)) ->
                add 0 "v1 manifest differs from its copy at the evidence base"
            | Some _ -> ()
        | None -> ()

        match manifestError with
        | Some _ -> ()
        | None ->
            if not manifest.IsEmpty then
                let headDigests = headBlobDigests root (manifest |> Map.toList |> List.map fst)

                for KeyValue(path, expected) in manifest do
                    let full = Path.Combine(root, path)
                    let workingOk = shaMatches (fileSha256 full) expected

                    let headOk =
                        if not (isRepoRoot root) then true
                        else
                            match headDigests.TryGetValue("HEAD:" + path) with
                            | true, digest -> shaMatches (Some digest) expected
                            | _ -> false

                    if not workingOk || not headOk then
                        findings.Add(
                            finding "MUT.v1-tampered" path 0
                                "file bytes differ from docs/evidence/v1-manifest.json or the file is missing"
                        )

                for relative in evidenceFiles do
                    if isV1LogPath relative && isMutationFile relative && not (manifest.ContainsKey relative) then
                        findings.Add(
                            finding "MUT.v1-new" relative 0
                                "unlisted v1 mutation log appears after the v1 freeze"
                        )
            else
                for relative in evidenceFiles do
                    if isV1LogPath relative && isMutationFile relative then
                        findings.Add(
                            finding "MUT.v1-new" relative 0
                                "v1 mutation log is not listed in docs/evidence/v1-manifest.json"
                        )

        List.ofSeq findings

    and private isMutationFile (relativePath: string) : bool =
        let directory = Path.GetDirectoryName relativePath
        String.Equals(Path.GetFileName directory, "mutations", StringComparison.Ordinal)

    let private mutationGoalDirectory (relativePath: string) : string =
        let mutations = Path.GetDirectoryName relativePath
        let goalDirectory = Path.GetDirectoryName mutations
        Path.GetFileName goalDirectory

    let private scanCore (root: string) : EvidenceState =
        let findings = ResizeArray<EvidenceFinding>()
        let baseInfo = resolveBase root
        let frozenList, _ = frozenFor root baseInfo
        let frozenSet = Set.ofList frozenList
        let headStems = headFrozenStems root
        let mergedStems = mergeBaseIds root baseInfo
        let legacy, legacyFindings = legacyFor root baseInfo mergedStems

        let evidenceMarkdown = Repo.enumerateSourceFiles root [ EvidenceDirectory ] [ ".md" ]
        let evidenceFiles = Repo.enumerateSourceFiles root [ EvidenceDirectory ] [ ".trx"; ".json"; ".txt" ]
        let goalMarkdown = Repo.enumerateSourceFiles root [ "goals" ] [ ".md" ]

        let markdownPaths =
            [ yield! evidenceMarkdown
              if File.Exists(Path.Combine(root, "docs", "design.md")) then
                  yield "docs/design.md"
              yield! goalMarkdown ]
            |> List.distinct

        let markdown =
            match readMarkdown root markdownPaths with
            | Ok value -> value
            | Error message ->
                findings.Add(finding "MUT.format" EvidenceDirectory 0 (sprintf "Markdown parse failed: %s" message))
                Map.empty

        let evidenceDocs =
            evidenceMarkdown
            |> List.choose (fun relative ->
                match markdown.TryFind relative with
                | Some file -> Some(relative, file)
                | None -> None)

        let tableFindings, rows, canonicalTables = collectTables evidenceDocs legacy
        let ids = rows |> List.map (fun row -> row.Id) |> Set.ofList
        let redRows = rows |> List.filter (fun row -> isRedResult ids row.Result) |> List.length
        findings.AddRange legacyFindings
        findings.AddRange tableFindings

        let designRows =
            match markdown.TryFind "docs/design.md" with
            | Some file -> goalTableRowsFromMarkdown file
            | None -> []

        let goalEntries = goalEntriesFrom markdown goalMarkdown

        match baseInfo.EnvError with
        | Some message -> findings.Add(finding "MUT.base-unresolved" FrozenRelative 0 message)
        | None -> ()

        let manifest, manifestError, manifestText = readManifestState root
        findings.AddRange(manifestFindings root baseInfo evidenceFiles manifest manifestError manifestText)

        let cited = HashSet<string>(StringComparer.Ordinal)
        let notes = ResizeArray<string>()
        let mutable fallbackRows = 0
        let cleanRows = Dictionary<string, ResizeArray<Row>>()
        let redInfos = ResizeArray<Row * string * LogData>()

        for row in rows do
            let result = row.Result
            let redNotRun = row.RedCell.Text = "not run"
            let greenNotRun = row.GreenCell.Text = "not run"
            let resultRed = isRedResult ids result
            let resultNotRun = result = "not run"
            let before = findings.Count

            let add rule path line message = findings.Add(finding rule path line message)

            if resultNotRun then
                if not (redNotRun && greenNotRun) then
                    add "MUT.not-run" row.EvidencePath row.Line "not run row must say 'not run' in both log cells"
            elif resultRed then
                if redNotRun || greenNotRun || row.RedCell.Text = "" || row.GreenCell.Text = "" then
                    add "MUT.not-run" row.EvidencePath row.Line "red row must cite both logs, not 'not run'"
            else
                add "MUT.not-run" row.EvidencePath row.Line "Result must be 'red' or 'not run'"

            if resultRed && not redNotRun && not greenNotRun then
                let frozen = frozenSet.Contains row.GoalStem
                let kind = citeKind row

                // An unsafe id never becomes part of a path, frozen or not.
                if frozen && not (isLogIdValid row.Id) then
                    add "MUT.log-name" row.EvidencePath row.Line "mutation id must be a safe file name"
                elif frozen then
                    // Fail closed: a frozen row whose two `.txt` logs are manifested is a v1 row; every other
                    // frozen row is v2 and must carry its descriptor plus the v2 log names for its log kind.
                    let v1Relative color = row.GoalStem + "/mutations/" + row.Id + "." + color + ".txt"

                    let isV1Row =
                        manifest.ContainsKey(EvidenceDirectory + "/" + v1Relative "red")
                        && manifest.ContainsKey(EvidenceDirectory + "/" + v1Relative "green")

                    if isV1Row then
                        for color, cell in [ "red", row.RedCell; "green", row.GreenCell ] do
                            let expected = v1Relative color

                            match cell.Links with
                            | [ target ] when target = expected ->
                                let resolved = EvidenceDirectory + "/" + target
                                cited.Add resolved |> ignore
                                if not (File.Exists(Path.Combine(root, resolved))) then
                                    add "MUT.log-missing" row.EvidencePath row.Line (sprintf "cited log '%s' does not exist" resolved)
                            | _ ->
                                add "MUT.log-name" row.EvidencePath row.Line
                                    (sprintf "log link must be '%s' relative to docs/evidence" expected)
                    else
                        let descriptorRelative = EvidenceDirectory + "/" + row.GoalStem + "/mutations/" + row.Id + ".json"
                        let required = ResizeArray<string>([ descriptorRelative ])

                        for color, cell in [ "red", row.RedCell; "green", row.GreenCell ] do
                            let expected = row.GoalStem + "/mutations/" + row.Id + logSuffix kind color

                            match cell.Links with
                            | [ target ] when target = expected -> required.Add(EvidenceDirectory + "/" + target)
                            | _ ->
                                add "MUT.log-name" row.EvidencePath row.Line
                                    (sprintf "log link must be '%s' relative to docs/evidence" expected)

                        for relative in required do
                            cited.Add relative |> ignore
                            if not (File.Exists(Path.Combine(root, relative))) then
                                add "MUT.log-missing" row.EvidencePath row.Line (sprintf "cited log '%s' does not exist" relative)
                else
                    let descriptorRelative = EvidenceDirectory + "/" + row.GoalStem + "/mutations/" + row.Id + ".json"
                    let descriptorFull = Path.Combine(root, descriptorRelative)
                    let descriptor =
                        if isLogIdValid row.Id then
                            cited.Add descriptorRelative |> ignore
                            readDescriptor descriptorFull
                        else
                            Error "mutation id must be a safe file name"

                    let redResolved = resolveLogCell row kind "red" row.RedCell add cited
                    let greenResolved = resolveLogCell row kind "green" row.GreenCell add cited

                    let redPath = redResolved |> Option.map (fun value -> Path.Combine(root, value))
                    let greenPath = greenResolved |> Option.map (fun value -> Path.Combine(root, value))

                    // Generated mutation artifacts are optional for a non-frozen goal. When all three
                    // files of a row are absent the row is an uncommitted plan entry; once any exists the
                    // committed set is validated strictly as before.
                    let uncommitted =
                        isLogIdValid row.Id
                        && not (File.Exists descriptorFull)
                        && (match redResolved, greenResolved with
                            | Some red, Some green ->
                                not (File.Exists(Path.Combine(root, red)))
                                && not (File.Exists(Path.Combine(root, green)))
                            | _ -> false)

                    if not uncommitted then
                        for resolved in [ redResolved; greenResolved ] |> List.choose id do
                            if not (File.Exists(Path.Combine(root, resolved))) then
                                add "MUT.log-missing" row.EvidencePath row.Line (sprintf "cited log '%s' does not exist" resolved)

                    match redResolved with
                    | Some resolved -> checkSize (Path.Combine(root, resolved)) (fun rule line message -> add rule resolved line message)
                    | None -> ()

                    match greenResolved with
                    | Some resolved -> checkSize (Path.Combine(root, resolved)) (fun rule line message -> add rule resolved line message)
                    | None -> ()

                    if File.Exists descriptorFull then
                        checkSize descriptorFull (fun rule line message -> add rule descriptorRelative line message)

                    match descriptor with
                    | Ok value ->
                        let expected = sprintf "%s:%d" value.Mutation.Path value.Mutation.Line

                        if not (List.contains expected row.MutationCodes) then
                            add "MUT.mutation-cell" row.EvidencePath row.Line
                                (sprintf "Mutation cell must carry the code span '%s'" expected)
                    | Error _ -> ()

                    match descriptor with
                    | Error message when not uncommitted -> add "MUT.format" descriptorRelative 0 message
                    | Error _ -> ()
                    | Ok value ->
                        if not (mutationPathAllowed root value.Mutation.Path) then
                            add "MUT.single-change" descriptorRelative 0
                                (sprintf "mutation path '%s' must be repo-relative under src/, tools/, tests/, .harness/ or bench/" value.Mutation.Path)

                        if value.Mutation.Old = value.Mutation.New then
                            add "MUT.single-change" descriptorRelative 0 "mutation replaces a line with itself (old == new)"

                        if value.Restored.Path <> value.Mutation.Path || value.Restored.Line <> value.Mutation.Line then
                            add "MUT.header-mismatch" descriptorRelative 0 "restored path/line must match the mutation path/line"

                        if mutationPathAllowed root value.Mutation.Path then
                            let path = value.Mutation.Path
                            let line = value.Mutation.Line
                            let oldLine = value.Mutation.Old

                            if isAncestor root value.Commit then
                                if not (blameLineIs root value.Commit path line oldLine) then
                                    add "MUT.old-text" descriptorRelative 0
                                        (sprintf "line %d of %s at %s is not the logged old line" line path value.Commit)
                            else
                                let headMatches =
                                    if isRepoRoot root then blameLineIs root "HEAD" path line oldLine
                                    else workingLineIs root path line oldLine

                                if headMatches then fallbackRows <- fallbackRows + 1
                                else
                                    add "MUT.commit-unknown" descriptorRelative 0
                                        (sprintf "commit %s is not an ancestor of HEAD and %s:%d does not hold the logged old line at HEAD" value.Commit path line)

                    let redData =
                        match redPath with
                        | Some path when File.Exists path ->
                            match loadLog path kind with
                            | Ok data ->
                                let relative = redResolved |> Option.defaultValue ""
                                redInfos.Add(row, relative, data)
                                Some(Ok data)
                            | Error message ->
                                add "MUT.format" (redResolved |> Option.defaultValue "") 0 message
                                Some(Error message)
                        | _ -> None

                    let greenData =
                        match greenPath with
                        | Some path when File.Exists path ->
                            match loadLog path kind with
                            | Ok data -> Some(Ok data)
                            | Error message ->
                                add "MUT.format" (greenResolved |> Option.defaultValue "") 0 message
                                Some(Error message)
                        | _ -> None

                    let citePresent (cite: string) (data: LogData) : bool =
                        match data with
                        | TrxData summary ->
                            summary.Results |> List.exists (fun item -> citeMatches "trx" cite (TestTrx.fullName item))
                        | HarnessData cases ->
                            cases |> List.exists (fun item -> citeMatches "harness" cite item.Name)

                    let testData = redData |> Option.bind (function Ok data -> Some data | Error _ -> None)
                    let testData =
                        match testData with
                        | Some data -> Some data
                        | None -> greenData |> Option.bind (function Ok data -> Some data | Error _ -> None)

                    match testData with
                    | Some data when not (citePresent row.Test data) ->
                        add "MUT.test-name" row.EvidencePath row.Line
                            (sprintf "cite '%s' does not match any test in the log" row.Test)
                    | _ -> ()

                    match redData with
                    | Some(Ok data) ->
                        match data with
                        | TrxData summary ->
                            if summary.Failed <= 0 || not (TestTrx.hasFailed summary row.Test) then
                                add "MUT.red-not-failed" (redResolved |> Option.defaultValue "") 0
                                    (sprintf "red TRX has no failed result for '%s'" row.Test)
                        | HarnessData cases ->
                            let failsAllCases = cases |> List.exists harnessFailed
                            let citedFails = cases |> List.exists (fun item -> citeMatches "harness" row.Test item.Name && harnessFailed item)

                            if not failsAllCases || not citedFails then
                                add "MUT.red-not-failed" (redResolved |> Option.defaultValue "") 0
                                    (sprintf "red self-test log has no failed case for '%s'" row.Test)
                    | _ -> ()

                    match greenData with
                    | Some(Ok data) ->
                        match data with
                        | TrxData summary ->
                            if not (TestTrx.completedClean summary) || not (TestTrx.hasPassed summary row.Test) then
                                add "MUT.green-not-passed" (greenResolved |> Option.defaultValue "") 0
                                    (sprintf "green TRX is not a completed clean run with a passed result for '%s'" row.Test)
                        | HarnessData cases ->
                            let allPass = cases |> List.forall harnessPassed
                            let citedPass = cases |> List.exists (fun item -> citeMatches "harness" row.Test item.Name && harnessPassed item)

                            if not allPass || not citedPass then
                                add "MUT.green-not-passed" (greenResolved |> Option.defaultValue "") 0
                                    (sprintf "green self-test log has no passed case for '%s'" row.Test)
                    | _ -> ()

                    if findings.Count = before then
                        match redResolved with
                        | Some resolved ->
                            let hasTableFinding =
                                tableFindings
                                |> List.exists (fun item ->
                                    item.Path = row.EvidencePath
                                    || item.Path = resolved
                                    || match greenResolved with
                                       | Some green -> green = item.Path
                                       | None -> false)

                            if not hasTableFinding then
                                match cleanRows.TryGetValue resolved with
                                | true, owners -> owners.Add row
                                | _ -> cleanRows.[resolved] <- ResizeArray([ row ])
                        | None -> ()

        let ownerOf (relative: string) : Row option =
            match cleanRows.TryGetValue relative with
            | true, owners when owners.Count = 1 -> Some owners.[0]
            | _ -> None

        let singleFailedCite (row: Row) (data: LogData) : bool =
            match data with
            | TrxData summary ->
                let failed =
                    summary.Results
                    |> List.filter (fun item -> String.Equals(item.Outcome, "Failed", StringComparison.Ordinal))
                    |> List.map TestTrx.fullName

                summary.Failed = 1 && failed = [ row.Test ]
            | HarnessData cases ->
                let failed =
                    cases
                    |> List.filter harnessFailed
                    |> List.map (fun item -> "harness:" + item.Name)

                failed = [ row.Test ]

        let distinctDescriptors (rows: Row list) : bool =
            let read row =
                let descriptorRelative = EvidenceDirectory + "/" + row.GoalStem + "/mutations/" + row.Id + ".json"

                match readDescriptor (Path.Combine(root, descriptorRelative)) with
                | Ok value -> Some(value.Mutation.Path, value.Mutation.Line, value.Mutation.Old, value.Mutation.New)
                | Error _ -> None

            let values = rows |> List.choose read
            values.Length = rows.Length
            && (values |> List.map (fun (path, line, _, _) -> path, line) |> List.distinct |> List.length) = rows.Length
            && (values |> List.map (fun (_, _, oldLine, newLine) -> oldLine, newLine) |> List.distinct |> List.length) = rows.Length

        let admissible (entries: (Row * string * LogData) list) : bool =
            let rows = entries |> List.map (fun (row, _, _) -> row)
            let groupIds = rows |> List.map (fun row -> row.Id) |> Set.ofList

            rows.Length = entries.Length
            && entries
               |> List.forall (fun (row, relative, _) ->
                   match ownerOf relative with
                   | Some owner -> owner.Id = row.Id && owner.EvidencePath = row.EvidencePath
                   | None -> false)
            && (rows |> List.map (fun row -> row.EvidencePath) |> List.distinct |> List.length) = 1
            && distinctDescriptors rows
            && entries
               |> List.forall (fun (row, _, _) ->
                   match sharedTarget groupIds row.Result with
                   | Some target -> not (String.Equals(target, row.Id, StringComparison.Ordinal))
                   | None -> false)
            && entries |> List.forall (fun (row, _, data) -> singleFailedCite row data)

        for group in redInfos |> Seq.groupBy (fun (_, _, data) -> logSignature data) do
            let _, entries = group
            let entryList = List.ofSeq entries
            let rows = entryList |> List.map (fun (row, _, _) -> row)
            let groupIds = rows |> List.map (fun row -> row.Id) |> List.distinct

            if groupIds.Length > 1 then
                if admissible entryList then
                    notes.Add(sprintf "INFO shared-signature %s" (String.concat ", " groupIds))
                else
                    for row, relative, _ in entryList do
                        findings.Add(
                            finding "MUT.duplicate-output" relative 0
                                (sprintf "same red signature as another id in [%s]" (String.concat ", " groupIds))
                        )
            else
                for row, relative, _ in entryList do
                    if (sharedTarget ids row.Result).IsSome then
                        findings.Add(
                            finding "MUT.duplicate-output" relative 0
                                "shared-signature does not name a colliding log"
                        )

        // Orphan logs and descriptors under docs/evidence/*/mutations/.
        for relative in evidenceFiles do
            if isMutationFile relative then
                let goalDirectory = mutationGoalDirectory relative
                let legacyKey = goalDirectory + ".md"

                if not (legacy.Contains legacyKey) && not (cited.Contains relative) then
                    findings.Add(finding "MUT.orphan-log" relative 0 "file is not cited by any mutation-proof row")

        findings.AddRange(lifecycleFindings root designRows goalEntries headStems mergedStems)

        let sorted =
            findings
            |> Seq.distinctBy (fun item -> item.Rule, item.Path, item.Line, item.Message)
            |> Seq.sortBy (fun item -> item.Path, item.Line, item.Rule)
            |> Seq.toList

        { Base = baseInfo
          Notes = List.ofSeq notes @ warningsFor root baseInfo headStems
          FallbackRows = fallbackRows
          CanonicalTables = canonicalTables
          RedRows = redRows
          Findings = sorted }

    let scan (root: string) : EvidenceFinding list = (scanCore root).Findings

    /// The `INFO`/`WARN` notes the scan derived (a self-test reads one by exact equality).
    let notes (root: string) : string list = (scanCore root).Notes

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
            [ basePart
              sprintf "%d canonical table(s)" state.CanonicalTables
              sprintf "%d red row(s)" state.RedRows
              sprintf "INFO %d rows accepted via HEAD-line fallback" state.FallbackRows ]
            @ state.Notes

        String.Join("; ", parts)
