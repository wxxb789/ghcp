namespace Ghcp.Harness

module SourceLiteralGuard =
    open System
    open System.Collections.Generic
    open System.IO
    open System.Text.Json
    open System.Text.Json.Nodes
    open Microsoft.VisualBasic.FileIO

    type Finding = { Rule: string; Path: string; Line: int; Message: string }
    type Report = { Findings: Finding array; Summary: string }

    let private prefix = "source-literal-guard."
    [<Literal>]
    let private baselineCommit = "a2763737eb3eae0fd5d37dea5a2f3daf9fe44102"
    [<Literal>]
    let private baselinePath = "docs/evidence/0007a-canonical-ir-chat-translation/test-timeout-baseline.json"
    let private unionsPath = "tests/Ghcp.CodecTests/Fixtures/AnthropicToChat/ir-union-members.json"

    [<Literal>]
    let ArtifactPath = "artifacts/source-literal-guard.json"

    let private failure id path message : Finding = { Rule = prefix + id; Path = path; Line = 0; Message = message }

    let private str (name: string) (node: JsonElement) = node.GetProperty(name).GetString()
    let private num (name: string) (node: JsonElement) = node.GetProperty(name).GetInt32()

    let private requireSuccess label (run: ProcCapture) =
        if run.ExitCode <> 0 then failwithf "%s exited %d\n%s\n%s" label run.ExitCode run.Stdout run.Stderr
        if run.Truncated then failwithf "%s output exceeded its capture limit" label

    let private hostFindings (findings: HostFinding list) : Finding array =
        [| for item in findings do
               let rule =
                   match item.Rule with
                   | "SCAN.sdk-mismatch" -> "sdk-mismatch"
                   | "SCAN.roslyn-behind" -> "roslyn-behind"
                   | "SCAN.parse" -> "parse"
                   | "SCAN.unbound" | "SCAN.compilation-error" -> "unbound"
                   | "SCAN.generator-failed" -> "generator-failed"
                   | _ -> "host"
               yield { Rule = prefix + rule; Path = item.Path; Line = item.Line; Message = item.Message } |]

    let private report timeoutAllowed (result: JsonElement) =
        let host = result.GetProperty "Host"
        let describe name =
            let assembly = host.GetProperty(name: string)
            sprintf "%s %s (%s)" name (str "Version" assembly) (str "Path" assembly)
        let stats = result.GetProperty "Stats"
        let totals =
            if stats.ValueKind = JsonValueKind.Null then ""
            else
                let n name = num name stats
                sprintf "%d scoped files (sha256 %s), %d Compile, %d references, %d analyzers, %d generators, %d generated trees, %d generator diagnostics; "
                    (n "ScopedFiles") (str "ScopedSha256" stats) (n "Compile") (n "References") (n "Analyzers")
                    (n "Generators") (n "GeneratedTrees") (n "GeneratorDiagnostics")
        let rules =
            [ for rule in result.GetProperty("Rules").EnumerateArray() ->
                  let id = str "Id" rule
                  let allowed = if id = "test-timeout" then defaultArg (Option.map fst timeoutAllowed) (num "Allowed" rule) else num "Allowed" rule
                  sprintf "%s=%d (%d allowed; %d witnesses)" id (num "Matches" rule) allowed (num "Witness" rule) ]
        { Findings =
            [| for item in result.GetProperty("Findings").EnumerateArray() do
                   let id, memberName, detail = str "Rule" item, str "Member" item, str "Message" item
                   let allowedByBaseline = id = "test-timeout" && (timeoutAllowed |> Option.exists (fun (_, entries: Set<_>) -> entries.Contains(memberName, detail)))
                   if not (item.GetProperty("Allowed").GetBoolean()) && not allowedByBaseline then
                       yield { Rule = prefix + id; Path = str "Path" item; Line = num "Line" item
                               Message = if memberName = "" then detail else memberName + ": " + detail } |]
          Summary = totals + String.concat "; " ([ describe "Roslyn"; describe "RoslynCSharp"; describe "Fcs"; str "Runtime" host ] @ rules) }

    let private withBootstrap root action =
        let stopwatch = Diagnostics.Stopwatch.StartNew()
        let temp = Directory.CreateTempSubdirectory("ghcp-timeout-baseline-")
        let worktree = Path.Combine(temp.FullName, "tree")
        try
            Proc.runCaptureIn root "git" [ "worktree"; "add"; "--detach"; worktree; baselineCommit ] |> requireSuccess "add timeout baseline worktree"
            try
                match AnalyzerHost.inspectSourceLiteral root worktree false with
                | Error findings ->
                    findings |> List.map (fun item -> sprintf "%s %s:%d %s" item.Rule item.Path item.Line item.Message)
                    |> String.concat "\n" |> invalidOp
                | Ok(result, _) -> action result stopwatch.Elapsed
            finally
                Proc.runCaptureIn root "git" [ "worktree"; "remove"; "--force"; worktree ] |> requireSuccess "remove timeout baseline worktree"
        finally
            if Directory.Exists temp.FullName then temp.Delete(recursive = true)

    let private timeoutEntries (result: JsonElement) =
        result.GetProperty("Findings").EnumerateArray()
        |> Seq.filter (fun item -> str "Rule" item = "test-timeout")
        |> Seq.toArray

    let private independentTimeouts (result: JsonElement) =
        let infrastructure = set [ "sdk-mismatch"; "roslyn-behind"; "parse"; "unbound"; "generator-failed" ]
        let bad =
            result.GetProperty("Findings").EnumerateArray()
            |> Seq.filter (fun item -> infrastructure.Contains(str "Rule" item))
            |> Seq.map (fun item -> sprintf "%s %s:%d %s" (str "Rule" item) (str "Path" item) (num "Line" item) (str "Message" item))
            |> Seq.toArray
        if bad.Length > 0 then invalidOp (String.concat "\n" bad)
        let entries = timeoutEntries result |> Array.map (fun item -> str "Member" item, str "Message" item) |> Set.ofArray
        if entries.IsEmpty then invalidOp "timeout baseline compiler produced no entries"
        entries

    let private writeJson path value =
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath path)) |> ignore
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonSerializerOptions(WriteIndented = true, NewLine = "\n")) + "\n")

    let writeTimeoutBaseline root baselineOutput reportOutput =
        withBootstrap root (fun result elapsed ->
            writeJson reportOutput result
            let entries = independentTimeouts result
            let count kind = entries |> Seq.filter (snd >> (=) kind) |> Seq.length
            let missing, over, sleep = count "missing", count "over", count "sleep"
            let files = timeoutEntries result |> Seq.filter (fun item -> str "Message" item = "missing") |> Seq.distinctBy (str "Path") |> Seq.length
            let summary = sprintf "%d missing in %d files, %d over, %d sleep; elapsed %.1fs" missing files over sleep elapsed.TotalSeconds
            if abs (missing - 258) * 10 > 258 || abs (over - 41) * 10 > 41
               || (timeoutEntries result |> Array.exists (fun item -> str "Message" item = "sleep" && Path.GetFileName(str "Path" item) <> "GhcpCliTests.cs")) then
                invalidOp ("timeout baseline outside the r12 tolerance: " + summary)
            writeJson baselineOutput {| schema = 1; commit = baselineCommit
                                        entries = [| for memberName, kind in entries -> {| ``member`` = memberName; kind = kind |} |] |}
            summary)

    let private readTimeoutBaseline (json: string) =
        use document = JsonDocument.Parse json
        let payload = document.RootElement
        if num "schema" payload <> 1 then invalidOp "expected test-timeout baseline schema 1"
        let entries =
            [| for entry in payload.GetProperty("entries").EnumerateArray() do
                   let memberName, kind = str "member" entry, str "kind" entry
                   if String.IsNullOrWhiteSpace memberName || (kind <> "missing" && kind <> "over" && kind <> "sleep") then
                       invalidOp "invalid test-timeout baseline member or kind"
                   yield memberName, kind |]
        let distinct = Set.ofArray entries
        if distinct.Count <> entries.Length then invalidOp "duplicate member/kind in test-timeout baseline"
        str "commit" payload, distinct

    let private timeoutBounds expected (frozen: Set<string * string>) baseEntries (commit, candidate) =
        let format (memberName, kind) = sprintf "%s (%s)" memberName kind
        [| if commit <> baselineCommit then yield "baseline commit must be " + baselineCommit
           for entry in Set.difference candidate frozen do yield "entry outside the frozen timeout baseline: " + format entry
           match expected with
           | Some exact ->
               for entry in Set.difference exact candidate do yield "missing entry from the independent bootstrap: " + format entry
           | None -> ()
           match baseEntries with
           | Some previous ->
               for entry in Set.difference candidate previous do yield "entry removed before the merge base: " + format entry
           | None -> () |]

    let private readFields (delimiter: string) (text: string) =
        use reader = new StringReader(text)
        use fields = new TextFieldParser(reader)
        fields.HasFieldsEnclosedInQuotes <- false
        fields.TrimWhiteSpace <- false
        fields.SetDelimiters delimiter
        let result = if fields.EndOfData then [||] else fields.ReadFields()
        if not fields.EndOfData then invalidOp "expected a single git history record"
        result

    let private firstAddition (additions: (string * string * bool) seq) =
        additions |> Seq.tryHead |> Option.bind (fun (sha, subject, ancestor) ->
            match readFields " " subject |> Array.toList with
            | "feat:" :: "Goal" :: "0007a" :: _ :: _ when ancestor -> Some sha
            | _ -> None)

    let private baselineBlob root revision =
        AnalyzerHost.readRevisionFile root revision baselinePath |> Option.map readTimeoutBaseline

    let private baselineAdditions root =
        let result = Proc.runCaptureIn root "git" [ "log"; "--full-history"; "--topo-order"; "--reverse"; "--diff-filter=A"
                                                    "--format=%H%x00%s"; "-z"; "HEAD"; "--"; baselinePath ]
        requireSuccess "read timeout baseline history" result
        let records = readFields "\000" result.Stdout
        if records.Length = 0 then [||]
        elif records.Length % 2 = 0 || records[records.Length - 1] <> "" then
            invalidOp "expected NUL-terminated Git commit and subject pairs"
        else
            // `git log HEAD` walks only ancestors of HEAD, including HEAD itself.
            [| for i = 0 to records.Length / 2 - 1 do yield records[i * 2], records[i * 2 + 1], true |]

    let private validateTimeoutBaseline root =
        let working = File.ReadAllText(Path.Combine(root, baselinePath)) |> readTimeoutBaseline
        let head = baselineBlob root "HEAD"
        let baseRevision = AnalyzerHost.evidenceBase root
        let baseLiteral = baselineBlob root baseRevision
        let frozen =
            if baseLiteral.IsNone then None
            else
                baselineAdditions root
                |> firstAddition
                |> Option.bind (fun sha -> baselineBlob root sha |> Option.map (fun literal -> sha, literal))
        let origin, frozenEntries, seconds =
            match frozen with
            | Some (sha, (commit, entries)) ->
                if commit <> baselineCommit then invalidOp "frozen baseline has the wrong source commit"
                sha, entries, None
            | None ->
                withBootstrap root (fun result elapsed -> baselineCommit, independentTimeouts result, Some elapsed.TotalSeconds)
        let exact = if baseLiteral.IsNone then Some frozenEntries else None
        let previous = baseLiteral |> Option.map (fun (commit, entries) ->
            if commit <> baselineCommit then invalidOp "merge-base baseline has the wrong source commit"
            entries)
        let errors =
            [| if head.IsNone && baseLiteral.IsSome then yield "HEAD deleted the timeout baseline"
               for copy in Seq.distinct (seq { yield working; yield! Option.toList head }) do
                   yield! timeoutBounds exact frozenEntries previous copy |]
        if errors.Length > 0 then invalidOp (String.concat "; " errors)
        snd working, origin, baseRevision, seconds

    let private baselinePlants () =
        let memberKey = "Plants.Frozen.Test()", "missing"
        let removed = "Plants.Removed.Test()", "over"
        let added = "Plants.Added.Test()", "sleep"
        let frozen = set [ memberKey; removed ]
        let previous = set [ memberKey ]
        let valid = timeoutBounds None frozen (Some previous) (baselineCommit, previous) |> Array.isEmpty
        let rejects exact original baseSet commit entries =
            not (timeoutBounds exact original baseSet (commit, entries) |> Array.isEmpty)
        let canonical = "original", "feat: Goal 0007a canonical IR (#42)", true
        let readdition = "latest", "test: restore previous file", true
        let history = [ canonical; readdition ] // additions ordered oldest first, as in the actual Git query
        let grown = Set.add added frozen
        [ "test-timeout.allowlist-grow", valid && rejects None frozen (Some grown) baselineCommit grown,
             "an extra entry does not belong to the independently frozen set"
          "test-timeout.baseline-bootstrap",
             (timeoutBounds (Some frozen) frozen None (baselineCommit, frozen) |> Array.isEmpty)
             && rejects (Some frozen) frozen None "other" frozen
             && rejects (Some frozen) frozen None baselineCommit (Set.add added frozen)
             && rejects (Some frozen) frozen None baselineCommit previous,
             "bootstrap requires the pinned commit and exact independent set"
          "test-timeout.baseline-readded",
             firstAddition history = Some "original" && firstAddition [ readdition ] = None
             && rejects None frozen (Some grown) baselineCommit grown
             && rejects None frozen (Some previous) baselineCommit frozen,
             "oldest eligible addition remains authoritative; the merge base also prevents reintroducing removed entries" ]

    let private enumerateUnions (node: JsonElement) =
        [ for property in node.EnumerateObject() -> property.Name, [ for item in property.Value.EnumerateArray() -> item.GetString() ] ]
        |> List.sortBy fst

    let private checkUnionFixture root (result: JsonElement) =
        let actual = enumerateUnions (result.GetProperty "Unions")
        let path = Path.Combine(root, unionsPath)
        if not (File.Exists path) then
            if actual.IsEmpty then [||]
            else [| failure "ir-union-members" unionsPath "missing Roslyn union member fixture; run source-literal-guard --write-unions" |]
        else
            try
                use stream = File.OpenRead path
                use document = JsonDocument.Parse stream
                if actual = enumerateUnions document.RootElement then [||]
                else [| failure "ir-union-members" unionsPath "IR union cases changed; run source-literal-guard --write-unions and cover the new cases" |]
            with
            | :? JsonException | :? InvalidOperationException ->
                [| failure "ir-union-members" unionsPath "expected a JSON object of union names to arrays of member names" |]

    let private inspectOutput root (result: JsonElement) =
        let output = JsonNode.Parse(result.GetRawText())
        let findings = ResizeArray<Finding>()
        let validated =
            if result.GetProperty("Stats").ValueKind = JsonValueKind.Null then None
            else
                findings.AddRange(checkUnionFixture root result)
                try Some(validateTimeoutBaseline root)
                with
                | :? IOException | :? JsonException | :? InvalidOperationException | :? KeyNotFoundException as ex ->
                    findings.Add(failure "test-timeout-baseline" baselinePath ex.Message)
                    None
        let allowances =
            validated |> Option.map (fun (allowed, origin, baseRevision, seconds) ->
                let actual = timeoutEntries result |> Array.map (fun entry -> str "Member" entry, str "Message" entry) |> Set.ofArray
                let mutable allowanceCount = 0
                for entry in output["Findings"].AsArray() do
                    if entry["Rule"].GetValue<string>() = "test-timeout" then
                        let key = entry["Member"].GetValue<string>(), entry["Message"].GetValue<string>()
                        if allowed.Contains key then entry["Allowed"] <- JsonValue.Create true
                        if entry["Allowed"].GetValue<bool>() then allowanceCount <- allowanceCount + 1
                for rule in output["Rules"].AsArray() do
                    if rule["Id"].GetValue<string>() = "test-timeout" then rule["Allowed"] <- JsonValue.Create allowanceCount
                output["TimeoutBaseline"] <-
                    JsonSerializer.SerializeToNode(
                        {| Origin = origin; MergeBase = baseRevision; BootstrapSeconds = seconds; EntryCount = allowed.Count
                           Stale = [| for memberName, kind in Set.difference allowed actual -> {| Member = memberName; Kind = kind |} |] |})
                allowanceCount, allowed)
        output["GuardFindings"] <- JsonSerializer.SerializeToNode(findings.ToArray())
        output, findings.ToArray(), allowances

    let private audit root configFile parserFiles =
        let clock = Diagnostics.Stopwatch.StartNew()
        let artifact = Path.Combine(root, ArtifactPath)
        match runChild root root configFile parserFiles with
        | Error problem ->
            writeJson artifact {| Schema = 1; GuardFindings = [| problem |]; ElapsedSeconds = clock.Elapsed.TotalSeconds |}
            { Findings = [| problem |]; Summary = "analyzer child unavailable" }, [||]
        | Ok document ->
            use document = document
            let result = document.RootElement
            let output, guardFindings, allowances = inspectOutput root configFile result
            output["Schema"] <- JsonValue.Create 1
            output["ElapsedSeconds"] <- JsonValue.Create clock.Elapsed.TotalSeconds
            writeJson artifact output
            let parsed = report allowances result
            let cases =
                [| for case in result.GetProperty("Cases").EnumerateArray() ->
                       str "Name" case, case.GetProperty("Passed").GetBoolean(), str "Detail" case |]
            { parsed with Findings = Array.append parsed.Findings guardFindings }, cases

    let inspect root configFile = audit root configFile None |> fst

    let summary report = report.Summary

    let writeUnions root configFile =
        let write (parsed: Report) (result: JsonElement) =
            let node = result.GetProperty "Unions"
            if parsed.Findings |> Array.exists (fun finding ->
                finding.Rule = prefix + "parse" || finding.Rule = prefix + "unbound" || finding.Rule = prefix + "generator-failed") then
                [| failure "ir-union-members" unionsPath "compiler errors prevent emitting a reliable union manifest" |]
            elif (enumerateUnions node).IsEmpty then
                [| failure "ir-union-members" unionsPath "no canonical IR union members were discovered" |]
            else
                let path = Path.Combine(root, unionsPath)
                Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
                // STJ emits the ordered object; retain the repository's LF convention on all hosts.
                File.WriteAllText(path, JsonSerializer.Serialize(node, JsonSerializerOptions(WriteIndented = true, NewLine = "\n")) + "\n")
                [||]
        match runChild root root configFile None with
        | Error finding -> { Findings = [| finding |]; Summary = "analyzer child unavailable" }
        | Ok document ->
            use document = document
            let result = document.RootElement
            let parsed = report None result
            let additional = write parsed result
            { parsed with Findings = Array.append parsed.Findings additional }

    let private parserFiles root =
        let areas = [ "--"; ".harness"; "tests"; "tools" ]
        let baseline = mergeBase root
        // Use the NUL-delimited path records, never a textual diff. Include local untracked additions.
        let changed = gitOutput root ([ "diff"; "--name-only"; "-z"; "--diff-filter=AM"; "--no-renames"; baseline ] @ areas) |> nulFields
        let untracked = gitOutput root ([ "ls-files"; "-z"; "--others"; "--exclude-standard" ] @ areas) |> nulFields
        let oldPaths = gitOutput root ([ "ls-tree"; "-r"; "--name-only"; "-z"; baseline ] @ areas) |> nulFields |> Set.ofArray
        let files = Dictionary<string, string>(StringComparer.Ordinal)
        for path in Array.append changed untracked |> Array.distinct |> Array.sort do
            if File.Exists(Path.Combine(root, path)) then
                let before =
                    match Path.GetExtension path with
                    | ".fs" | ".fsi" | ".fsx" | ".cs" when oldPaths.Contains path -> gitOutput root [ "show"; baseline + ":" + path ]
                    | _ -> null
                files.Add(path, before)
        files

    let selfTests root configFile =
        let files = parserFiles root
        let audit, plants = audit root configFile (Some files)
        let detail =
            if audit.Findings.Length = 0 then audit.Summary
            else audit.Findings |> Array.map (fun f -> sprintf "%s %s:%d %s" f.Rule f.Path f.Line f.Message) |> String.concat "; "
        let project = XDocument.Load(Path.Combine(root, AnalyzerProject))
        let lockless = LockfileGuard.sdkAnalyzerLockExemption AnalyzerProject project
        project.Root.Add(XElement(XName.Get "ItemGroup", XElement(XName.Get "PackageReference", XAttribute(XName.Get "Include", "Plant"))))
        let packageRequiresLock = not (LockfileGuard.sdkAnalyzerLockExemption AnalyzerProject project)
        let aligned = analyzerCompileDrift project |> List.isEmpty
        let first = project.Descendants(XName.Get "Compile") |> Seq.head
        let last = project.Descendants(XName.Get "Compile") |> Seq.last
        first.Remove()
        last.AddAfterSelf first
        let catchesReorder = analyzerCompileDrift project |> List.isEmpty |> not
        [ yield prefix + "clean", audit.Findings.Length = 0, detail
          yield "harness-compile.analyzer-lockfile", lockless && packageRequiresLock, "only the SDK-only analyzer project is lockfile-free"
          yield "harness-compile.analyzer-manifest-drift", aligned && catchesReorder, "compile items must match the child loader list in order"
          yield! baselinePlants ()
          yield! plants ]
