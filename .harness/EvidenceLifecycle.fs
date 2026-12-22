namespace Ghcp.Harness

module EvidenceLifecycle =

    open System
    open System.Collections.Generic
    open System.IO

    type BaseInfo =
        { BaseCommit: string option
          MergeBase: string option
          Source: string
          EnvError: string option
          Unresolved: bool }

    [<Literal>]
    let EvidenceDirectory = "docs/evidence"

    [<Literal>]
    let FrozenRelative = ".harness/evidence-frozen.txt"

    [<Literal>]
    let LegacyRelative = ".harness/evidence-legacy.txt"

    let normalizePath (path: string) : string =
        Path.TrimEndingDirectorySeparator(Path.GetFullPath path)

    // Mutable caches: the evidence guard resolves the same commit and path many times per scan.
    let mutable private gitCache : Map<string * string, int * string * string> = Map.empty
    let mutable private gitCaptureCache : Map<string * string, Proc.ProcessResult> = Map.empty

    let private gitArgumentsKey (arguments: string list) = String.Join("\u0000", arguments |> List.toArray)

    let private gitCaptureCached (root: string) (arguments: string list) : Proc.ProcessResult =
        let key = normalizePath root, gitArgumentsKey arguments

        match gitCaptureCache.TryFind key with
        | Some value -> value
        | None ->
            let result = Proc.runCaptureIn root "git" arguments
            gitCaptureCache <- gitCaptureCache.Add(key, result)
            result

    let gitRaw (root: string) (arguments: string list) : int * string * string =
        let key = normalizePath root, gitArgumentsKey arguments

        match gitCache.TryFind key with
        | Some value -> value
        | None ->
            let result = Proc.runCaptureIn root "git" arguments
            let value = result.ExitCode, result.Stdout, result.Stderr
            gitCache <- gitCache.Add(key, value)
            value

    let private firstLine (text: string) : string =
        match EvidenceResults.textLines text with
        | head :: _ -> head
        | [] -> ""

    let isRepoRoot (root: string) : bool =
        let marker = Path.Combine(root, ".git")
        if not (Directory.Exists marker) && not (File.Exists marker) then false
        else
            let code, stdout, _ = gitRaw root [ "rev-parse"; "--show-toplevel" ]
            let top = firstLine stdout
            code = 0 && not (String.IsNullOrWhiteSpace top) && EvidenceResults.samePath top root

    let parseStemList (text: string) : string list =
        EvidenceResults.textLines text
        |> List.filter (fun line ->
            not (String.IsNullOrWhiteSpace line)
            && not (List.contains line HarnessList.historicalHeaders))

    // ---- Goal status and Markdown tables ----

    let firstStatusWord (raw: string) : string =
        if String.IsNullOrWhiteSpace raw then ""
        else
            let fields = EvidenceResults.textFields [| " "; "\t" |] raw
            match fields |> List.filter (String.IsNullOrWhiteSpace >> not) with
            | head :: _ -> head
            | [] -> ""

    let goalStatusFromMarkdown (file: EvidenceResults.MdFile) : Result<int * string, string> =
        let hasTitle =
            file.Headings
            |> List.exists (fun heading -> heading.Level = 1 && heading.Line = 1)

        if not hasTitle then
            Error "goal metadata must follow the title and a blank line"
        else
            let statusLine =
                file.Paragraphs
                |> List.tryPick (fun paragraph ->
                    let fields = EvidenceResults.textFields [| ":" |] paragraph.Text

                    match fields with
                    | name :: rest when name = "Status" ->
                        let value = String.Join(":", rest)
                        Some(paragraph.Line, value)
                    | _ -> None)

            match statusLine with
            | None -> Error "goal metadata is missing a Status: field"
            | Some(line, value) ->
                let status = firstStatusWord value

                match status with
                | "Done" | "Ready" | "Blocked" | "Provisional" -> Ok(line, status)
                | _ -> Error(sprintf "unrecognized goal status '%s'" status)

    /// Goal-file entries for `lifecycleFindings`, taken from the analyzer child's Markdown parse.
    let goalEntriesFrom
        (markdown: Map<string, EvidenceResults.MdFile>)
        (goalPaths: string list)
        : (string * Result<int * string, string>) list =
        goalPaths
        |> List.choose (fun relative ->
            match markdown.TryFind relative with
            | Some file -> Some(Path.GetFileNameWithoutExtension relative, goalStatusFromMarkdown file)
            | None -> None)

    let goalTableRowsFromMarkdown (file: EvidenceResults.MdFile) : (string * string * int) list =
        [ for table in file.Tables do
              let goalColumn = table.Header |> List.tryFindIndex (fun cell -> cell = "Goal")
              let statusColumn = table.Header |> List.tryFindIndex (fun cell -> cell = "Status")

              match goalColumn, statusColumn with
              | Some goalIndex, Some statusIndex ->
                  for row in table.Rows do
                      let cells = List.toArray row.Cells

                      if cells.Length > goalIndex && cells.Length > statusIndex then
                          let goalCell = cells.[goalIndex]
                          let statusCell = cells.[statusIndex]

                          match goalCell.Links with
                          | link :: _ ->
                              let stem = Path.GetFileNameWithoutExtension link

                              if not (String.IsNullOrWhiteSpace stem) then
                                  yield stem, statusCell.Text, row.Line
                          | [] -> ()
              | _ -> () ]

    // ---- Git history ----

    let stemId (stem: RepoPath) : string =
        let pieces = (RepoPath.value stem).Split([| '-' |], StringSplitOptions.None)
        pieces.[0]

    let private splitTitleFields (subject: string) : string list =
        EvidenceResults.textFields [| " " |] subject

    let private titleGoalId (goalIds: string list) (subject: string) : string option =
        let pieces = splitTitleFields subject
        let kinds = set [ "feat:"; "fix:"; "docs:"; "chore:"; "refactor:"; "test:"; "perf:" ]

        match pieces with
        | kind :: "Goal" :: id :: _ :: _ when kinds.Contains kind && List.contains id goalIds -> Some id
        | _ -> None

    let mergedGoalIdsAt (root: string) (mergeBase: string) : string list =
        if not (isRepoRoot root) then []
        else
            let tree = gitCaptureCached root [ "ls-tree"; "-r"; "-z"; "--name-only"; "--end-of-options"; mergeBase ]

            let goalIds =
                if tree.ExitCode <> 0 then []
                else
                    GitZ.records (GitZOutput.fromCapture tree)
                    |> List.choose (fun path ->
                        let value = RepoPath.value path
                        let directory = Path.GetDirectoryName value
                        let extension = Path.GetExtension value
                        let stem = Path.GetFileNameWithoutExtension value

                        if String.Equals(directory, "goals", StringComparison.Ordinal)
                           && String.Equals(extension, ".md", StringComparison.Ordinal)
                           && not (String.IsNullOrWhiteSpace stem) then
                            Some(stemId (RepoPath.wrap stem))
                        else
                            None)

            let result = gitCaptureCached root [ "log"; "--first-parent"; "-z"; "--format=%s"; "--end-of-options"; mergeBase ]

            if result.ExitCode <> 0 then []
            else
                GitZ.records (GitZOutput.fromCapture result)
                |> List.choose (fun record ->
                    titleGoalId goalIds (RepoPath.value record))
                |> List.distinct

    let resolveBase (root: string) : BaseInfo =
        let repo = isRepoRoot root

        let resolveCommit (reference: string) =
            if not repo then None
            else
                let code, stdout, _ = gitRaw root [ "rev-parse"; "--verify"; "--end-of-options"; reference + "^{commit}" ]
                if code = 0 then
                    let value = firstLine stdout
                    if String.IsNullOrWhiteSpace value then None else Some value
                else None

        let mergeBase (commit: string) =
            if not repo then None
            else
                let code, stdout, _ = gitRaw root [ "merge-base"; "--end-of-options"; "HEAD"; commit ]
                if code = 0 then
                    let value = firstLine stdout
                    if String.IsNullOrWhiteSpace value then None else Some value
                else None

        // `GHCP_MUTATION_EVIDENCE_BASE` lets CI pass `HEAD` for mutation-evidence freezing on
        // post-squash main pushes while keeping `GHCP_EVIDENCE_BASE` at the prior main commit for
        // scrape-guard / banned-api ratchet comparison. On PRs and local runs it is unset.
        let mutationEnv = Environment.GetEnvironmentVariable "GHCP_MUTATION_EVIDENCE_BASE"
        let envName, envValue =
            if not (String.IsNullOrWhiteSpace mutationEnv) then "GHCP_MUTATION_EVIDENCE_BASE", mutationEnv
            else "GHCP_EVIDENCE_BASE", Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        if not (String.IsNullOrWhiteSpace envValue) then
            let reference = envValue

            match resolveCommit reference with
            | None ->
                { BaseCommit = None
                  MergeBase = None
                  Source = "env"
                  EnvError = Some(sprintf "%s=%s does not resolve to a commit" envName reference)
                  Unresolved = true }
            | Some commit ->
                match mergeBase commit with
                | Some merge ->
                    { BaseCommit = Some commit; MergeBase = Some merge; Source = "env"; EnvError = None; Unresolved = false }
                | None ->
                    { BaseCommit = Some commit
                      MergeBase = None
                      Source = "env"
                      EnvError = Some(sprintf "%s=%s has no merge base with HEAD" envName reference)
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
        let path = Path.Combine(root, FrozenRelative)

        if File.Exists path then
            HarnessList.read (HarnessList.file root FrozenRelative)
        else []

    let private frozenAtCommit (root: string) (commit: string) : string list option =
        if not (isRepoRoot root) then None
        else
            let code, stdout, _ = gitRaw root [ "show"; "--end-of-options"; commit + ":" + FrozenRelative ]
            if code = 0 then Some(parseStemList stdout) else None

    let frozenFor (root: string) (baseInfo: BaseInfo) : string list * bool =
        match baseInfo.MergeBase with
        | None -> [], false
        | Some merge ->
            match frozenAtCommit root merge with
            | Some stems -> stems, false
            | None ->
                let merged =
                    mergedGoalIdsAt root merge
                    |> List.map (fun id -> id)
                    |> Set.ofList

                let head =
                    headFrozenStems root
                    |> List.filter (fun stem -> merged.Contains(stemId (RepoPath.wrap stem)))

                head, true

    let private subjectGoalId (goalIds: string list) (root: string) : string option =
        if not (isRepoRoot root) then None
        else
            let code, stdout, _ = gitRaw root [ "log"; "-1"; "--format=%s"; "HEAD" ]
            if code <> 0 then None
            else titleGoalId goalIds (firstLine stdout)

    let warningsFor (root: string) (baseInfo: BaseInfo) (headStems: string list) : string list =
        match baseInfo.MergeBase with
        | None -> []
        | Some merge ->
            let tree = gitCaptureCached root [ "ls-tree"; "-r"; "-z"; "--name-only"; "--end-of-options"; merge ]

            let goalIds =
                if tree.ExitCode <> 0 then []
                else
                    GitZ.records (GitZOutput.fromCapture tree)
                    |> List.choose (fun path ->
                        let value = RepoPath.value path
                        let directory = Path.GetDirectoryName value
                        let extension = Path.GetExtension value
                        let stem = Path.GetFileNameWithoutExtension value

                        if String.Equals(directory, "goals", StringComparison.Ordinal)
                           && String.Equals(extension, ".md", StringComparison.Ordinal)
                           && not (String.IsNullOrWhiteSpace stem) then
                            Some(stemId (RepoPath.wrap stem))
                        else
                            None)

            let mergedAtBase = mergedGoalIdsAt root merge |> Set.ofList
            let parentStems = frozenAtCommit root (merge + "^") |> Option.defaultValue []
            let parentSet = Set.ofList parentStems
            let added = headStems |> List.filter (fun stem -> not (parentSet.Contains stem))
            let subject = subjectGoalId goalIds root

            added
            |> List.filter (fun stem ->
                let id = stemId (RepoPath.wrap stem)
                let alreadyMerged = mergedAtBase.Contains id

                let titleMatches =
                    match subject with
                    | Some titleId -> titleId = id
                    | None -> false

                not alreadyMerged && not titleMatches)
            |> List.map (fun stem -> sprintf "WARN squash title does not mark goal %s merged" stem)

    // ---- Legacy list (text until 0002f) ----

    let private parseLegacyText (text: string) : (string * string * int) list =
        let entries = ResizeArray<string * string * int>()

        use reader = new StringReader(text)
        use parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(reader)
        parser.SetDelimiters [| "#" |]
        parser.TrimWhiteSpace <- true
        parser.HasFieldsEnclosedInQuotes <- false

        let mutable lineNumber = 0

        while not parser.EndOfData do
            let fields = parser.ReadFields()
            lineNumber <- lineNumber + 1

            if not (isNull fields) && fields.Length > 0 then
                let name = fields.[0]
                let reason = if fields.Length > 1 then fields.[1] else ""

                if not (String.IsNullOrWhiteSpace name) then
                    entries.Add(name, reason, lineNumber)

        List.ofSeq entries

    let private legacyEntriesFromFile (root: string) : (string * string * int) list =
        let path = Path.Combine(root, LegacyRelative)
        if File.Exists path then parseLegacyText (File.ReadAllText path) else []

    let private reasonContainsMuFormat (reason: string) : bool =
        EvidenceResults.textFields [| ":" |] reason
        |> List.exists (fun field -> field = "MUT.format")

    let private bootstrapLegacy =
        set [ "0001-walking-skeleton.md"; "0002-harness-completion.md"
              "0003-github-auth-token-lifecycle.md"; "0019-m365-broker-chain-winrt.md"
              "m365-auth-aot-spike.md"; "0002b-test-egress-guard.md" ]

    let legacyFor (root: string) (baseInfo: BaseInfo) (mergedIds: string list) =
        let entries = legacyEntriesFromFile root

        let baseEntries =
            baseInfo.MergeBase
            |> Option.bind (fun commit ->
                let code, stdout, _ = gitRaw root [ "show"; "--end-of-options"; commit + ":" + LegacyRelative ]
                if code = 0 then Some(parseLegacyText stdout) else None)

        let merged = Set.ofList mergedIds
        let findings = ResizeArray<EvidenceResults.EvidenceFinding>()
        let add line message = findings.Add(EvidenceResults.finding "MUT.legacy-entry" LegacyRelative line message)
        let mutable admitted = Set.empty

        for name, reason, line in entries do
            let evidence = EvidenceDirectory + "/" + name

            let validName =
                let fileName = Path.GetFileName name
                String.Equals(fileName, name, StringComparison.Ordinal)
                && not (Path.IsPathRooted name)
                && String.Equals(Path.GetExtension name, ".md", StringComparison.Ordinal)
                && not (EvidenceResults.hasParentSegment name)

            let exists =
                if not validName then false
                elif isRepoRoot root then
                    let commit = defaultArg baseInfo.MergeBase "HEAD"
                    let code, _, _ = gitRaw root [ "cat-file"; "-e"; "--end-of-options"; commit + ":" + evidence ]
                    code = 0
                else
                    File.Exists(Path.Combine(root, evidence))

            let stem = Path.GetFileNameWithoutExtension name
            let goalMerged =
                baseInfo.MergeBase.IsNone
                || String.Equals(name, "m365-auth-aot-spike.md", StringComparison.Ordinal)
                || merged.Contains(stemId (RepoPath.wrap stem))

            let listed =
                match baseInfo.MergeBase, baseEntries with
                | None, _ -> true
                | Some _, Some prior ->
                    prior
                    |> List.exists (fun (priorName, _, _) -> String.Equals(priorName, name, StringComparison.Ordinal))
                | Some _, None ->
                    bootstrapLegacy.Contains name
                    || (String.Equals(name, "0004-config-catalog-operator-routes.md", StringComparison.Ordinal)
                        && reasonContainsMuFormat reason)

            if String.IsNullOrWhiteSpace reason then
                add line (sprintf "%s requires a # reason" name)

            if not exists then
                add line (sprintf "%s is absent at the evidence base" evidence)

            if not goalMerged then
                add line (sprintf "%s does not belong to a merged goal at the evidence base" name)

            if not listed then
                add line (sprintf "%s is not on the closed legacy list" name)

            if not (String.IsNullOrWhiteSpace reason) && exists && goalMerged && listed then
                admitted <- Set.add name admitted

        let baseNameSet =
            baseEntries
            |> Option.map (List.map (fun (name, _, _) -> name) >> Set.ofList)

        match baseInfo.MergeBase, baseNameSet with
        | Some _, None ->
            for name in Set.difference bootstrapLegacy (entries |> List.map (fun (name, _, _) -> name) |> Set.ofList) do
                add 0 (sprintf "bootstrap legacy list is missing %s" name)
        | _ -> ()

        admitted, List.ofSeq findings

    // ---- Lifecycle ----

    let lifecycleFindings
        (root: string)
        (tableRows: (string * string * int) list)
        (goalEntries: (string * Result<int * string, string>) list)
        (headStems: string list)
        (mergedIds: string list)
        : EvidenceResults.EvidenceFinding list =
        let findings = ResizeArray<EvidenceResults.EvidenceFinding>()
        let tableMap = Dictionary<string, string * int>()

        for stem, status, line in tableRows do
            tableMap.TryAdd(stem, (status, line)) |> ignore

        let goalFiles =
            let directory = Path.Combine(root, "goals")

            if Directory.Exists directory then
                Directory.EnumerateFiles(directory, "*.md", SearchOption.TopDirectoryOnly)
                |> Seq.map (fun path -> Path.GetFileNameWithoutExtension path)
                |> Seq.sort
                |> Seq.toList
            else []

        let goalMap = Dictionary<string, Result<int * string, string>>()

        for stem, entry in goalEntries do
            goalMap.TryAdd(stem, entry) |> ignore

        let tableKeys = tableMap.Keys |> Seq.toList
        let goalKeys = goalFiles @ (goalEntries |> List.map fst)
        let headSet = Set.ofList headStems
        let mergedSet = Set.ofList mergedIds
        let stems = Seq.concat [ tableKeys; goalKeys; headStems ] |> Seq.distinct |> Seq.toList

        let goalIds =
            goalFiles
            |> List.map (fun stem -> stemId (RepoPath.wrap stem))
            |> Set.ofList

        for stem in stems do
            if not (goalIds.Contains(stemId (RepoPath.wrap stem))) then
                findings.Add(EvidenceResults.finding "MUT.lifecycle" "docs/design.md" 0 (sprintf "goal stem %s has no goal id" stem))

        for stem in stems do
            let tableEntry =
                match tableMap.TryGetValue stem with
                | true, value -> Some value
                | _ -> None

            let goalPath = "goals/" + stem + ".md"

            let fileEntry =
                match goalMap.TryGetValue stem with
                | true, value -> value
                | _ ->
                    let full = Path.Combine(root, goalPath)
                    if File.Exists full then Error "goal was not parsed from Markdown" else Error "goal file is missing"

            let tableWord =
                match tableEntry with
                | Some(status, _) -> firstStatusWord status
                | None -> ""

            let fileWord =
                match fileEntry with
                | Ok(_, status) -> status
                | Error _ -> ""

            let goalLine =
                match fileEntry with
                | Ok(line, _) -> line
                | Error _ -> 0

            if tableWord = "done" then
                findings.Add(
                    EvidenceResults.finding "MUT.lifecycle" "docs/design.md" 0
                        (sprintf "goal %s goal-table status word '%s' is not exactly 'Done'" stem tableWord)
                )

            if fileWord = "done" then
                findings.Add(
                    EvidenceResults.finding "MUT.lifecycle" goalPath goalLine
                        (sprintf "goal %s goal-file status word '%s' is not exactly 'Done'" stem fileWord)
                )

            match fileEntry with
            | Error message -> findings.Add(EvidenceResults.finding "MUT.lifecycle" goalPath 0 message)
            | Ok _ -> ()

            let tableDone = tableWord = "Done"
            let fileDone = fileWord = "Done"
            let frozen = headSet.Contains stem

            if not (tableDone = fileDone && fileDone = frozen) then
                let path, line =
                    match tableEntry with
                    | Some(_, rowLine) -> "docs/design.md", rowLine
                    | None ->
                        match fileEntry with
                        | Ok(fileLine, _) -> goalPath, fileLine
                        | Error _ -> FrozenRelative, 0

                findings.Add(
                    EvidenceResults.finding "MUT.lifecycle" path line
                        (sprintf
                            "goal %s disagrees: goal-table Done=%b, goal-file Done=%b, frozen=%b"
                            stem
                            tableDone
                            fileDone
                            frozen)
                )

            let id = stemId (RepoPath.wrap stem)

            if mergedSet.Contains id && not (tableDone && fileDone && frozen) then
                let path, line =
                    match tableEntry with
                    | Some(_, rowLine) -> "docs/design.md", rowLine
                    | None -> goalPath, 1

                findings.Add(
                    EvidenceResults.finding "MUT.lifecycle" path line
                        (sprintf "goal %s is merged at the base but is not Done in goal-table, goal-file and frozen list" stem)
                )

        List.ofSeq findings

    let mergeBaseIds (root: string) (baseInfo: BaseInfo) : string list =
        match baseInfo.MergeBase with
        | Some merge -> mergedGoalIdsAt root merge
        | None -> []
