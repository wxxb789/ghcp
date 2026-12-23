namespace Ghcp.Harness

module EvidenceLifecycle =

    open System
    open System.Collections.Generic
    open System.IO
    open System.Text
    open System.Text.RegularExpressions
    open EvidenceLog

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
        Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/')
    let gitCache = Dictionary<string * string, int * string * string>()
    let gitRaw (root: string) (arguments: string list) : int * string * string =
        let key = normalizePath root, String.Join("\u0000", arguments)
        match gitCache.TryGetValue key with
        | true, value -> value
        | _ ->
            let result = Proc.runCaptureIn root "git" arguments
            let value = result.ExitCode, result.Stdout, result.Stderr
            gitCache.[key] <- value
            value
    let isRepoRoot (root: string) : bool =
        let marker = Path.Combine(root, ".git")
        if not (Directory.Exists marker) && not (File.Exists marker) then false
        else
            let code, stdout, _ = gitRaw root [ "rev-parse"; "--show-toplevel" ]
            code = 0 && String.Equals(normalizePath (stdout.Trim()), normalizePath root, StringComparison.OrdinalIgnoreCase)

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
                let code, stdout, _ = gitRaw root [ "rev-parse"; "--verify"; "--end-of-options"; reference + "^{commit}" ]
                if code = 0 then Some(stdout.Trim()) else None
        let mergeBase (commit: string) =
            if not repo then None
            else
                let code, stdout, _ = gitRaw root [ "merge-base"; "--end-of-options"; "HEAD"; commit ]
                if code = 0 then Some(stdout.Trim()) else None
        // `GHCP_MUTATION_EVIDENCE_BASE` lets CI pass `HEAD` for mutation-evidence freezing on
        // post-squash main pushes while keeping `GHCP_EVIDENCE_BASE` at the prior main commit for
        // scrape-guard / banned-api ratchet comparison. On PRs and local runs it is unset.
        let mutationEnv = Environment.GetEnvironmentVariable "GHCP_MUTATION_EVIDENCE_BASE"
        let envName, envValue =
            if not (String.IsNullOrWhiteSpace mutationEnv) then "GHCP_MUTATION_EVIDENCE_BASE", mutationEnv
            else "GHCP_EVIDENCE_BASE", Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        if not (String.IsNullOrWhiteSpace envValue) then
            let reference = envValue.Trim()
            match resolveCommit reference with
            | None ->
                { BaseCommit = None; MergeBase = None; Source = "env"
                  EnvError = Some(sprintf "%s=%s does not resolve to a commit" envName reference); Unresolved = true }
            | Some commit ->
                match mergeBase commit with
                | Some merge ->
                    { BaseCommit = Some commit; MergeBase = Some merge; Source = "env"; EnvError = None; Unresolved = false }
                | None ->
                    { BaseCommit = Some commit; MergeBase = None; Source = "env"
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
        let path = Path.Combine(root, FrozenRelative.Replace('/', Path.DirectorySeparatorChar))
        if File.Exists path then parseStemList (File.ReadAllText path) else []
    let private frozenAtCommit (root: string) (commit: string) : string list option =
        if not (isRepoRoot root) then None
        else
            let code, stdout, _ = gitRaw root [ "show"; "--end-of-options"; commit + ":" + FrozenRelative ]
            if code = 0 then Some(parseStemList stdout) else None
    let private squashTitle = Regex(@"^[a-z]+(\([^)]*\))?: Goal (\d{4}[a-z]?)\b.* \(#\d+\)$", RegexOptions.Compiled)
    let mergedGoalIdsAt (root: string) (mergeBase: string) : string list =
        if not (isRepoRoot root) then []
        else
            let code, stdout, _ = gitRaw root [ "log"; "--first-parent"; "--format=%s"; "--end-of-options"; mergeBase ]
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
    let warningsFor (root: string) (baseInfo: BaseInfo) (headStems: string list) : string list =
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
    // ---- Goal lifecycle ----

    let private firstStatusWord (raw: string) : string =
        let parts = raw.Split([| ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries)
        if parts.Length = 0 then "" else parts.[0]

    // The evidence reader still uses the canonical BCL-only goal preamble until Goal 0002e.
    let private readGoalStatus (path: string) =
        try
            use parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(path)
            parser.TrimWhiteSpace <- false
            parser.HasFieldsEnclosedInQuotes <- false
            parser.SetDelimiters(" ", "\t")
            let title = parser.ReadFields()
            if isNull title || title.Length < 2 || title.[0] <> "#" || parser.ReadLine() <> "" then
                Error "goal metadata must follow the title and a blank line"
            else
                let line = int parser.LineNumber
                let fields = parser.ReadFields()
                if isNull fields || fields.Length < 2 || fields.[0] <> "Status:" then
                    Error "goal metadata is missing a Status: field"
                else
                    let index = Array.FindIndex(fields, 1, Predicate<string>(String.IsNullOrWhiteSpace >> not))
                    let status = if index < 0 then "" else fields.[index]
                    if GoalStatus.isKnown status then Ok(line, status)
                    else Error(sprintf "unrecognized goal status '%s'" status)
        with
        | :? FileNotFoundException | :? DirectoryNotFoundException -> Error "goal file is missing"
        | :? Microsoft.VisualBasic.FileIO.MalformedLineException -> Error "goal metadata could not be parsed"
        | :? IOException as ex -> Error("cannot read goal metadata: " + ex.Message)
        | :? UnauthorizedAccessException as ex -> Error("cannot read goal metadata: " + ex.Message)

    let lifecycleFindings (root: string) tableRows (headStems: string list) (mergedIds: string list) : EvidenceFinding list =
        let findings = ResizeArray<EvidenceFinding>()
        let tableMap = Dictionary<string, string * int>()
        for stem, status, line in tableRows do tableMap.[stem] <- (status, line)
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

        for stem in stems do
            let tableEntry = match tableMap.TryGetValue stem with | true, value -> Some value | _ -> None
            let goalPath = "goals/" + stem + ".md"
            let fileEntry = readGoalStatus (Path.Combine(root, goalPath))
            let tableDone =
                match tableEntry with
                | None -> false
                | Some(status, line) ->
                    let word = firstStatusWord status
                    if not (GoalStatus.isKnown word) then
                        findings.Add(finding "MUT.lifecycle" "docs/design.md" line (sprintf "goal %s has unrecognized goal-table status '%s'" stem word))
                    word = "Done"
            match fileEntry with
            | Error message -> findings.Add(finding "MUT.lifecycle" goalPath 0 message)
            | Ok _ -> ()
            let fileDone = match fileEntry with Ok(_, "Done") -> true | _ -> false
            let frozen = headSet.Contains stem
            if not (tableDone = fileDone && fileDone = frozen) then
                let path, line =
                    match tableEntry with
                    | Some(_, rowLine) -> "docs/design.md", rowLine
                    | None ->
                        match fileEntry with
                        | Ok(fileLine, _) -> goalPath, fileLine
                        | Error _ -> FrozenRelative, 0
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

    let mergeBaseIds (root: string) (baseInfo: BaseInfo) : string list =
        match baseInfo.MergeBase with
        | Some merge -> mergedGoalIdsAt root merge
        | None -> []

    let private legacyEntries (text: string) =
        splitLines text
        |> Array.mapi (fun index line ->
            let parts = line.Split('#', 2)
            parts.[0].Trim(), (if parts.Length = 2 then parts.[1].Trim() else ""), index + 1)
        |> Array.filter (fun (name, _, _) -> name <> "")

    let private bootstrapLegacy =
        set [ "0001-walking-skeleton.md"; "0002-harness-completion.md"
              "0003-github-auth-token-lifecycle.md"; "0019-m365-broker-chain-winrt.md"
              "m365-auth-aot-spike.md"; "0002b-test-egress-guard.md" ]

    let legacyFor root (baseInfo: BaseInfo) mergedIds =
        let path = Path.Combine(root, LegacyRelative)
        let entries = if File.Exists path then legacyEntries (File.ReadAllText path) else [||]
        let names = entries |> Array.map (fun (name, _, _) -> name) |> Set.ofArray
        let baseline =
            baseInfo.MergeBase |> Option.bind (fun commit ->
                let code, stdout, _ = gitRaw root [ "show"; "--end-of-options"; commit + ":" + LegacyRelative ]
                if code = 0 then Some(legacyEntries stdout |> Array.map (fun (name, _, _) -> name) |> Set.ofArray)
                else None)
        let merged = Set.ofList mergedIds
        let findings = ResizeArray<EvidenceFinding>()
        let add line message = findings.Add(finding "MUT.legacy-entry" LegacyRelative line message)
        let mutable admitted = Set.empty
        for name, reason, line in entries do
            let evidence = EvidenceDirectory + "/" + name
            let exists =
                if not (regex @"^[A-Za-z0-9][A-Za-z0-9._-]*\.md$" name) then false
                elif isRepoRoot root then
                    let commit = defaultArg baseInfo.MergeBase "HEAD"
                    let code, _, _ = gitRaw root [ "cat-file"; "-e"; "--end-of-options"; commit + ":" + evidence ]
                    code = 0
                else File.Exists(Path.Combine(root, evidence))
            let goalMerged =
                baseInfo.MergeBase.IsNone || not (regex @"^\d{4}[a-z]?-" name) || merged.Contains(stemId name)
            let listed =
                match baseInfo.MergeBase, baseline with
                | None, _ -> true
                | Some _, Some prior -> prior.Contains name
                | Some _, None ->
                    bootstrapLegacy.Contains name
                    || (name = "0004-config-catalog-operator-routes.md" && reason.Contains("MUT.", ord))
            if reason = "" then add line (sprintf "%s requires a # reason" name)
            if not exists then add line (sprintf "%s is absent at the evidence base" evidence)
            if not goalMerged then add line (sprintf "%s does not belong to a merged goal at the evidence base" name)
            if not listed then add line (sprintf "%s is not on the closed legacy list" name)
            if reason <> "" && exists && goalMerged && listed then admitted <- Set.add name admitted
        if baseInfo.MergeBase.IsSome && baseline.IsNone then
            for name in Set.difference bootstrapLegacy names do
                add 0 (sprintf "bootstrap legacy list is missing %s" name)
        admitted, List.ofSeq findings
