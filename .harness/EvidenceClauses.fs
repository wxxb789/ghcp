namespace Ghcp.Harness

module EvidenceClauses =

    open System
    open System.Collections.Generic
    open System.IO
    open System.IO.Enumeration
    open System.Security.Cryptography
    open System.Text.Json
    open System.Xml

    let private selfTestOriginFile = CaseResults.selfTestOriginFile
    let private pinnedReference = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f"
    let private expectedSuites = [ "test/codec"; "test/host"; "test-aot/jit"; "test-aot/aot" ]

    let private expectedReports =
        [ for rid in TrxCounters.tier1Rids do
              for suite in expectedSuites do
                  yield "tier1", rid, suite
          for suite in expectedSuites do
              yield "egress-deny", "linux-x64", suite ]

    let private suiteProjects =
        Map.ofList
            [ "test/codec", "Ghcp.CodecTests"
              "test/host", "Ghcp.HostTests"
              "test-aot/jit", "Ghcp.CodecTests"
              "test-aot/aot", "Ghcp.CodecTests" ]

    /// The report file is named after its own suite folder, so `test/codec` yields `codec.trx`.
    let reportPath (directory: string) = Path.Combine(directory, Path.GetFileName directory + ".trx")

    /// The MTP switches that make a run publish exactly `reportPath directory`.
    let trxSwitches (directory: string) =
        [ "--report-trx"; "--report-trx-filename"; Path.GetFileName directory + ".trx" ]

    let private invalid format = Printf.ksprintf (fun s -> raise (InvalidDataException s)) format

    let private requireCodeAncestor root commit =
        if not (TrxCounters.isCommitSha commit)
           || (Proc.runCaptureIn root "git" [ "merge-base"; "--is-ancestor"; "--end-of-options"; commit; "HEAD" ]).ExitCode <> 0 then
            invalid "CI code commit %s is not a full SHA that is an ancestor of HEAD" commit

    let private nonEvidencePathError commit head = sprintf "non-evidence paths changed between %s and %s" commit head

    let private requireEvidencePaths root environment commit head =
        // A literal pathspec also matches descendants if the file becomes a directory. A
        // singleton character class makes Git match the entire allowed filename as a glob.
        // Disable rename detection so the forbidden side of a rename cannot disappear.
        let result =
            Proc.runCapture root environment (Some(TimeSpan.FromSeconds 30.0)) "git"
                [ "diff"; "--quiet"; "--no-renames"; "--ignore-submodules=none"; "--end-of-options"; commit; head; "--"; "."
                  ":(top,exclude,glob)goals/0007a-canonical-ir-chat-translation.m[d]"
                  ":(top,exclude,glob)docs/design.m[d]"
                  ":(top,exclude,glob).harness/evidence-frozen.tx[t]"
                  ":(top,exclude,glob)docs/evidence/**" ]

        match result.ExitCode with
        | 0 -> ()
        | 1 -> raise (InvalidDataException(nonEvidencePathError commit head))
        | code -> invalid "git diff could not check evidence paths between %s and %s (exit %d): %s" commit head code result.Stderr

    let private requireEvidenceOnlyCommits root commit head =
        requireCodeAncestor root commit
        requireEvidencePaths root [] commit head

    type private Plans =
        { Clauses: byte array
          SelfTests: byte array
          CountThresholds: byte array
          Smoke: byte array }

    let private readPlans read =
        { Clauses = read "clauses.json"
          SelfTests = read "selftest-expected.json"
          CountThresholds = read "count-thresholds.json"
          Smoke = read "smoke-expected.json" }

    let private planChangedError name commit = sprintf "%s differs from CI code commit %s" name commit
    let private missingBlobError name revision = sprintf "%s is not available in commit %s" name revision
    let private changedBlobError name = sprintf "%s differs from its committed evidence bytes" name

    let private committedBlob root environment revision name =
        let objectName = revision + ":" + CaseResults.evidenceRelativeDirectory + "/" + name
        let result =
            Proc.runCapture root environment (Some(TimeSpan.FromSeconds 30.0)) "git"
                [ "rev-parse"; "--verify"; "--end-of-options"; objectName ]
        if result.ExitCode <> 0 || result.Truncated then invalid "%s" (missingBlobError name revision)
        result.Stdout

    let private verifiedBytes root name objectId =
        let bytes = File.ReadAllBytes(Path.Combine(CaseResults.evidenceDirectory root, name))
        // Match the Git SHA-1 blob identity over the same raw bytes that the verifier will parse.
        // In particular, no text decoding or newline conversion precedes the self-test digest check.
        use hash = IncrementalHash.CreateHash HashAlgorithmName.SHA1
        let header = "blob " + bytes.Length.ToString(Globalization.CultureInfo.InvariantCulture) + "\u0000"
        hash.AppendData(Text.Encoding.ASCII.GetBytes header)
        hash.AppendData bytes
        let localId = hash.GetHashAndReset() |> Convert.ToHexStringLower
        if objectId <> localId + "\n" && objectId <> localId + "\r\n" then invalid "%s" (changedBlobError name)
        bytes

    let private readCommittedArtifact root environment revision name =
        committedBlob root environment revision name |> verifiedBytes root name

    let private requireCodePlans root environment commit head =
        readPlans (fun name ->
            let codeBlob = committedBlob root environment commit name
            if codeBlob <> committedBlob root environment head name then invalid "%s" (planChangedError name commit)
            verifiedBytes root name codeBlob)

    let private requireEvidenceCode root head commit =
        requireEvidenceOnlyCommits root commit head
        requireCodePlans root [] commit head

    let private isEvidenceError (error: exn) =
        error :? InvalidDataException || error :? IOException || error :? JsonException || error :? XmlException
        || error :? InvalidOperationException || error :? KeyNotFoundException || error :? FormatException

    let private verdict action =
        try
            action ()
            Ok ()
        with
        | error when isEvidenceError error -> Error error.Message

    let pathProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-evidence-paths-")
        let tree = directory.FullName
        let timeout = Some(TimeSpan.FromSeconds 30.0)
        let environment =
            [ "GIT_CONFIG_NOSYSTEM", Some "1"; "GIT_CONFIG_GLOBAL", Some(Path.Combine(tree, "unused-git-config"))
              "GIT_CONFIG_PARAMETERS", None; "GIT_CONFIG_COUNT", None; "GIT_DIR", None; "GIT_WORK_TREE", None
              "GIT_INDEX_FILE", None; "GIT_OBJECT_DIRECTORY", None; "GIT_COMMON_DIR", None; "GIT_TEMPLATE_DIR", None ]

        let write relative =
            let path = Path.Combine(tree, relative)
            Directory.CreateDirectory(Repo.parentDirectory path) |> ignore
            File.WriteAllText(path, "fixture\n")

        let commit message =
            Proc.runCapture tree environment timeout "git" [ "add"; "-A" ] |> Proc.requireSuccess "git add (evidence path proof)"
            Proc.runCapture tree environment timeout "git"
                [ "-c"; "user.name=fixture"; "-c"; "user.email=fixture@example.invalid"; "commit"; "-q"; "-m"; message ]
            |> Proc.requireSuccess "git commit (evidence path proof)"

        try
            Proc.runCapture tree environment timeout "git" [ "init"; "-q"; "-b"; "main" ] |> Proc.requireSuccess "git init (evidence path proof)"
            let evidencePath name = Path.Combine(CaseResults.evidenceRelativeDirectory, name)
            write (evidencePath "counts.json")
            for name in [ "clauses.json"; "selftest-expected.json"; "count-thresholds.json"; "smoke-expected.json" ] do
                write (evidencePath name)
            commit "baseline"
            write "docs/evidence/file with spaces.json"
            write "docs/design.md"
            write "goals/0007a-canonical-ir-chat-translation.md"
            write ".harness/evidence-frozen.txt"
            File.WriteAllText(Path.Combine(tree, evidencePath "count-thresholds.json"), "changed plan\n")
            commit "allowed paths"
            write "src/forbidden.cs"
            commit "outside path"
            File.Delete(Path.Combine(tree, "docs/design.md"))
            write "docs/design.md/forbidden.md"
            commit "descendant of allowed file"

            let diff before after = verdict (fun () -> requireEvidencePaths tree environment before after)
            let rejects before after = diff before after = Error(nonEvidencePathError before after)
            let plan revision = verdict (fun () -> requireCodePlans tree environment revision "HEAD" |> ignore)
            let pinnedPlan = plan "HEAD~2" = Ok () && plan "HEAD~3" = Error(planChangedError "count-thresholds.json" "HEAD~3")
            let read name = verdict (fun () -> readCommittedArtifact tree environment "HEAD" name |> ignore)
            let committed = read "counts.json" = Ok ()
            File.AppendAllText(Path.Combine(tree, evidencePath "counts.json"), "dirty\n")
            let dirty = read "counts.json" = Error(changedBlobError "counts.json")
            write (evidencePath "untracked.json")
            let untracked = read "untracked.json" = Error(missingBlobError "untracked.json" "HEAD")
            let passed = diff "HEAD~3" "HEAD~2" = Ok () && rejects "HEAD~2" "HEAD~1" && rejects "HEAD~1" "HEAD"
                         && pinnedPlan && committed && dirty && untracked
            "evidence-clauses.path-outside", passed, "only evidence paths pass; changed plans and dirty or untracked substitutes fail"
        finally
            for file in directory.EnumerateFiles("*", SearchOption.AllDirectories) do
                if file.IsReadOnly then file.IsReadOnly <- false
            directory.Delete(true)

    let private jsonString (row: JsonElement) (key: string) =
        match row.TryGetProperty key with
        | false, _ -> None
        | true, value when value.ValueKind = JsonValueKind.String && not (String.IsNullOrWhiteSpace(value.GetString())) ->
            Some(value.GetString())
        | _ -> invalid "%s must be a non-empty JSON string" key

    type private RegenerateReport =
        { Head: string
          GhcProxyCommit: string
          Committed: bool
          Differences: int }

    let private regenerateReport (row: JsonElement) =
        { Head = (jsonString row "head" |> Option.defaultValue "")
          GhcProxyCommit = (jsonString row "ghcProxyCommit" |> Option.defaultValue "")
          Committed = row.GetProperty("committed").GetBoolean()
          Differences = row.GetProperty("differences").GetArrayLength() }

    let private regenerateErrors (commit: string) (report: RegenerateReport) =
        [ if not (TrxCounters.isCommitSha commit) then yield "code commit is not a full SHA"
          if report.Head <> commit then yield sprintf "head %s does not match code commit %s" report.Head commit
          if not report.Committed then yield "committed is not true (dirty or uncommitted tree)"
          if report.GhcProxyCommit <> pinnedReference then yield sprintf "ghcProxyCommit %s does not match %s" report.GhcProxyCommit pinnedReference
          if report.Differences <> 0 then yield sprintf "differences lists %d entries" report.Differences ]

    let private parseRegenerate (text: string) =
        use document = JsonDocument.Parse text
        regenerateReport document.RootElement

    let regenerateProof () =
        let commit = "1111111111111111111111111111111111111111"
        let other = "2222222222222222222222222222222222222222"

        let document head committed differences =
            let entries = if differences then "[\"fixture\"]" else "[]"
            sprintf """{"head":"%s","ghcProxyCommit":"%s","committed":%b,"differences":%s}""" head pinnedReference committed entries

        let passes text = regenerateErrors commit (parseRegenerate text) |> List.isEmpty
        let valid = document commit true false
        let mismatchedHead = document other true false
        let uncommitted = document commit false false
        let differences = document commit true true
        let passed = passes valid && not (passes mismatchedHead) && not (passes uncommitted) && not (passes differences)
        "evidence-clauses.regenerate", passed, "regenerate head, committed, pinned reference and empty differences are enforced"

    let private selfTestOriginErrors expectedCommit expectedRun expectedAttempt (commit, runId, attempt, job, rid, suite) =
        [ if (commit, runId, attempt) <> (expectedCommit, expectedRun, expectedAttempt) then
              yield "self-test report belongs to a different CI commit, run or attempt"
          if job <> "guards" then yield sprintf "self-test report belongs to unexpected CI job %s" job
          if suite <> "self-test" then yield sprintf "self-test report has unexpected suite %s" suite
          if not (List.contains rid TrxCounters.tier1Rids) then
              yield sprintf "self-test report belongs to unexpected RID %s" rid ]

    let selfTestOriginProof () =
        let commit = "1111111111111111111111111111111111111111"
        let other = "2222222222222222222222222222222222222222"
        let valid = commit, 7L, 2L, "guards", "linux-x64", "self-test"
        let passes origin = (selfTestOriginErrors commit 7L 2L origin).IsEmpty
        let passed =
            passes valid
            && not (passes (other, 7L, 2L, "guards", "linux-x64", "self-test"))
            && not (passes (commit, 8L, 2L, "guards", "linux-x64", "self-test"))
            && not (passes (commit, 7L, 3L, "guards", "linux-x64", "self-test"))
            && not (passes (commit, 7L, 2L, "tier1", "linux-x64", "self-test"))
            && not (passes (commit, 7L, 2L, "guards", "linux-x64", "test/codec"))
            && not (passes (commit, 7L, 2L, "guards", "not-a-rid", "self-test"))
        "evidence-clauses.self-test-origin", passed, "self-test origin must match the TRX commit, run, attempt and guard provenance"

    let private selfTestOriginPath (path: string) = Path.Combine(Path.GetDirectoryName(Path.GetFullPath path), selfTestOriginFile)

    let private writeOrigin path (run: TrxCounters.RunOrigin) job rid suite digest =
        TrxCounters.writeJson path
            {| commit = run.Commit; runId = run.RunId; runAttempt = run.Attempt; job = job; rid = rid; suite = suite; sha256 = digest |}

    let private writeSelfTestOrigin path run job rid =
        writeOrigin (selfTestOriginPath path) run job rid "self-test" (TrxCounters.sha256File path)

    let private reportDirectory root egressDirectory =
        let artifacts = Path.Combine(root, "artifacts")
        let relativeSuite = Path.GetRelativePath(Path.Combine(artifacts, "test-egress"), egressDirectory)
        Path.Combine(artifacts, "test-results", relativeSuite)

    /// Each test invocation gets a distinct folder under `artifacts/test-results/<check>/<suite>`, so
    /// JIT, AOT and HostTests cannot clobber one another and the report path follows the egress tree.
    let prepareReportDirectory root egressDirectory =
        let directory = reportDirectory root egressDirectory
        if Directory.Exists directory then
            Directory.Delete(directory, recursive = true)

        Directory.CreateDirectory directory |> ignore
        directory

    let reportFile root egressDirectory = reportDirectory root egressDirectory |> reportPath

    let recordReportOrigin root directory (result: Proc.ProcessResult) =
        // Local reports are useful diagnostics, but cannot supply a CI code-commit attestation.
        let commit = Environment.GetEnvironmentVariable "GHCP_CI_CODE_COMMIT"

        if not (isNull commit) then
            let run = TrxCounters.ciRun root
            let report = reportPath directory
            if result.ExitCode = 0 then
                if not (File.Exists report) then invalid "successful CI test run did not publish TRX: %s" directory
                let rawJob = Environment.GetEnvironmentVariable "GITHUB_JOB"
                let job = match TrxCounters.logicalCiJob rawJob with Some value -> value | None -> invalid "unexpected GITHUB_JOB %s for CI test report %s" rawJob directory
                let rid = Host.hostRuntimeIdentifier ()
                let baseDirectory = Path.Combine(root, "artifacts", "test-results")
                let fullPath = Path.GetFullPath directory

                match expectedReports |> List.tryFind (fun (expectedJob, expectedRid, suite) ->
                    job = expectedJob && rid = expectedRid && Path.GetFullPath(Path.Combine(baseDirectory, suite)) = fullPath) with
                | Some (_, _, suite) when
                    (rawJob = "tier1" || rawJob = "egress-deny" || rawJob = "egress-deny-tests"
                     || ((rawJob = "tier1-test" || rawJob = "tier1-test-tests")
                         && (suite = "test/codec" || suite = "test/host"))
                     || ((rawJob = "tier1-aot" || rawJob = "tier1-aot-tests")
                         && (suite = "test-aot/jit" || suite = "test-aot/aot"))) ->
                    writeOrigin (Path.Combine(directory, TrxCounters.ciOriginFile)) run job rid suite (TrxCounters.sha256File report)
                | None -> invalid "unexpected CI job, RID or suite: %s/%s/%s" job rid directory
                | Some _ -> invalid "unexpected CI job, RID or suite: %s/%s/%s" rawJob rid directory
        result

    let recordSelfTestOrigin root path =
        let commit = Environment.GetEnvironmentVariable "GHCP_CI_CODE_COMMIT"

        if not (isNull commit) then
            if not (File.Exists path) then
                invalid "self-test report was not written: %s" path

            let run = TrxCounters.ciRun root
            let rid = Host.hostRuntimeIdentifier ()

            if not (List.contains rid TrxCounters.tier1Rids) then
                invalid "guard host RID %s is not a tier 1 RID" rid

            let rawJob = Environment.GetEnvironmentVariable "GITHUB_JOB"
            let job =
                if rawJob = "guards" || rawJob = "guards-selftest" then "guards"
                else invalid "unexpected GITHUB_JOB %s for CI self-test report %s" rawJob path

            writeSelfTestOrigin path run job rid

    let private parsePlan (root: JsonElement) =
        let tests = HashSet<string * string>()
        let commands = HashSet<string * string>()
        for row in root.EnumerateArray() do
            if (row.EnumerateObject() |> Seq.length) <> 2 then
                invalid "a clause entry must have exactly two properties"

            match jsonString row "clause", jsonString row "testFqn", jsonString row "command" with
            | Some clause, Some test, None when tests.Add((clause, test)) -> ()
            | Some clause, None, Some command when commands.Add((clause, command)) -> ()
            | _ -> invalid "the clause map must have distinct entries naming either one test FQN or one command"

        if tests.Count = 0 then invalid "the clause map does not name any test FQNs"
        Set.ofSeq tests, Set.ofSeq commands

    let private readJsonBytes (bytes: byte[]) parse =
        use document = JsonDocument.Parse(ReadOnlyMemory<byte>(bytes), JsonDocumentOptions(AllowDuplicateProperties = false))
        parse document.RootElement

    let private readTrx (path: string) digest rid project (add: string -> unit) =
        let report = TrxCounters.readAttestedReport path digest
        let counters = report.Counters

        match TrxCounters.completionError path report with
        | Some message -> invalid "%s" message
        | None -> ()

        let mutable skipped = 0

        for result in report.Results do
            TrxCounters.requireProject path project result
            let fqn = result.ClassName.FullName + "." + result.MethodName

            match result.Outcome with
            | "Passed" -> add fqn
            | "NotExecuted" when TrxCounters.allowsSkip rid result.ClassName.FullName result.MethodName -> skipped <- skipped + 1
            | outcome -> invalid "%s has a non-Passed result %s (%s)" path fqn outcome

        if counters.Failed <> 0 || counters.Passed + skipped <> counters.Total || counters.Passed <= 0 then
            invalid "%s is not a fully passing report" path

    let private requireMappedTests path digest rid project (tests: seq<string>) =
        let requested = HashSet<string>(tests, StringComparer.Ordinal)
        readTrx path digest rid project (fun test -> requested.Remove test |> ignore)
        if requested.Count <> 0 then
            invalid "%s does not contain passing results for %s" path (requested |> Seq.sort |> String.concat ", ")

    let private testsByProject tests =
        let projects = suiteProjects.Values |> Seq.distinct |> Seq.toArray
        tests
        |> Seq.map snd
        |> Seq.groupBy (fun (test: string) ->
            projects |> Array.tryFind (fun project -> FileSystemName.MatchesSimpleExpression((project + ".*").AsSpan(), test.AsSpan(), ignoreCase = false))
            |> Option.defaultWith (fun () -> invalid "clause test does not belong to a CI test project: %s" test))
        |> Map.ofSeq

    let private parseAttestation row =
        let key = TrxCounters.requiredString row "job", TrxCounters.requiredString row "rid", TrxCounters.requiredString row "suite"
        key, TrxCounters.parseDigest row

    let private parseOrigin path row =
        let run = TrxCounters.parseRun path row
        let key, digest = parseAttestation row
        run, key, digest

    let private readOrigin (trxPath: string) =
        let path = Path.Combine(Path.GetDirectoryName trxPath, TrxCounters.ciOriginFile)
        TrxCounters.readJson path (parseOrigin path)

    let private requireReportMatrix reports =
        let seen = HashSet<string * string * string>()
        let digests = HashSet<string>(StringComparer.Ordinal)
        for path, ((job, rid, suite) as key), digest in reports do
            if not (List.contains key expectedReports) then invalid "%s has unexpected CI report key %s/%s/%s" path job rid suite
            if not (seen.Add key) then invalid "%s duplicates CI report %s/%s/%s" path job rid suite
            if not (digests.Add digest) then invalid "%s repeats a CI report digest" path

        let missing =
            [ for ((job, rid, suite) as key) in expectedReports do
                  if not (seen.Contains key) then yield sprintf "%s/%s/%s" job rid suite ]

        if not missing.IsEmpty then invalid "missing expected CI reports: %s" (String.concat ", " missing)

    let private readMatrix (files: string array) =
        if files.Length = 0 then invalid "no TRX files found"
        let mutable commonRun = None
        let reports =
            [ for path in files do
                  let run, key, digest = readOrigin path
                  match commonRun with
                  | None -> commonRun <- Some run
                  | Some expected when expected <> run -> invalid "%s belongs to a different CI commit, run or attempt" path
                  | _ -> ()
                  yield path, key, digest ]
        requireReportMatrix reports
        Option.get commonRun, reports

    let private verifyReceipt path (row: JsonElement) (tests: Set<string * string>, commands: Set<string * string>) =
        if (row.EnumerateObject() |> Seq.length) <> 6 then invalid "%s has an unexpected receipt shape" path
        let exactMappings property valueProperty fieldCount expected check =
            let mappings = HashSet<string * string>()
            for entry in row.GetProperty(property: string).EnumerateArray() do
                if (entry.EnumerateObject() |> Seq.length) <> fieldCount then
                    invalid "%s %s has an unexpected mapping shape" path property
                let clause = TrxCounters.requiredString entry "clause"
                let value = TrxCounters.requiredString entry valueProperty
                if not (mappings.Add((clause, value))) then invalid "%s %s duplicates %s: %s" path property clause value
                check entry clause value

            if not (mappings.SetEquals expected) then
                invalid "%s %s does not exactly match clauses.json" path property

        exactMappings "entries" "testFqn" 3 tests (fun entry clause test ->
            if TrxCounters.requiredString entry "outcome" <> "Passed" then invalid "%s: %s (%s) is not Passed" path clause test)
        exactMappings "commands" "command" 2 commands (fun _ _ _ -> ())
        seq { for report in row.GetProperty("reports").EnumerateArray() do
                  if (report.EnumerateObject() |> Seq.length) <> 4 then invalid "%s has an unexpected report shape" path
                  let key, digest = parseAttestation report
                  yield path, key, digest }
        |> requireReportMatrix

    let private verifyCounts run (plan: JsonElement) (rows: JsonElement) =
        let remaining = Dictionary<string * string * string, int>()
        for name, project, threshold in TrxCounters.parseThresholds "count-thresholds.json" plan do
            for rid in TrxCounters.tier1Rids do
                remaining.Add((project, rid, name), threshold)
        if remaining.Count <> 63 then invalid "count-thresholds.json must define 63 tier-1 count rows"

        for row in rows.EnumerateArray() do
            if (row.EnumerateObject() |> Seq.length) <> 10 then invalid "counts.json has an unexpected row shape"
            let field = TrxCounters.requiredString row
            let key = field "project", field "rid", field "class"
            let project, rid, name = key
            let label = sprintf "counts.json %s/%s/%s" project rid name
            if TrxCounters.parseRun label row <> run then invalid "%s belongs to a different CI commit, run or attempt" label
            match remaining.TryGetValue key with
            | false, _ -> invalid "%s is unexpected or duplicated" label
            | true, threshold ->
                remaining.Remove key |> ignore
                if row.GetProperty("threshold").GetInt32() <> threshold then
                    invalid "%s does not match its threshold of %d" label threshold
                let counters: TrxCounters.Counters =
                    { Total = row.GetProperty("total").GetInt32()
                      Passed = row.GetProperty("passed").GetInt32()
                      Failed = row.GetProperty("failed").GetInt32() }
                if counters.Failed <> 0 then invalid "%s must have zero failed tests" label
                match TrxCounters.failure threshold counters with
                | Some reason -> invalid "%s: %s" label reason
                | None -> ()

        if remaining.Count <> 0 then invalid "counts.json is missing %d expected tier-1 rows" remaining.Count

    let private parseSmokePlan (row: JsonElement) =
        let expected = HashSet<string>(StringComparer.Ordinal)
        for item in row.EnumerateArray() do
            let name = item.GetString()
            if String.IsNullOrWhiteSpace name || not (expected.Add name) then
                invalid "smoke-expected.json has an empty or duplicate case name"
        if expected.Count = 0 then invalid "smoke-expected.json has no required cases"
        expected

    let private verifySmoke path rid (expected: HashSet<string>) (report: JsonElement) =
        if report.GetProperty("schema_version").GetInt32() <> 1 then invalid "%s has an unsupported smoke schema" path
        if TrxCounters.requiredString report "rid" <> rid then invalid "%s does not report RID %s" path rid
        if not (report.GetProperty("ok").GetBoolean()) then invalid "%s reports smoke failure" path
        let seen = HashSet<string>(StringComparer.Ordinal)
        for check in report.GetProperty("checks").EnumerateArray() do
            let name = TrxCounters.requiredString check "name"
            if not (seen.Add name) then invalid "%s repeats smoke check %s" path name
            if TrxCounters.requiredString check "status" <> "pass" then invalid "%s did not pass smoke check %s" path name
            if check.GetProperty("detail").ValueKind <> JsonValueKind.String then invalid "%s has invalid detail for smoke check %s" path name
        if seen.Count = 0 then invalid "%s has no smoke checks" path
        for name in expected do
            // The smoke producer omits this off-Windows check on Windows. A reported check must still pass.
            if not (seen.Contains name) && (rid <> "win-x64" || name <> "m365 token unavailable off Windows") then
                invalid "%s is missing smoke check %s" path name

    let private selfTestDigestError path sidecar = sprintf "%s does not match the SHA-256 in %s" path sidecar

    let private verifySelfTestBytes plan (expected: TrxCounters.RunOrigin) path (bytes: byte[]) sidecar sidecarBytes =
        let run, (job, rid, suite), digest = readJsonBytes sidecarBytes (parseOrigin sidecar)
        let origin = run.Commit, run.RunId, run.Attempt, job, rid, suite

        match selfTestOriginErrors expected.Commit expected.RunId expected.Attempt origin with
        | [] -> ()
        | errors -> invalid "%s: %s" path (String.concat "; " errors)

        if (SHA256.HashData bytes |> Convert.ToHexStringLower) <> digest then
            raise (InvalidDataException(selfTestDigestError path sidecar))

        readJsonBytes plan (fun cases -> CaseResults.verifySelfTests cases path (ReadOnlyMemory<byte>(bytes)))

    let private verifySelfTest plan expected path =
        let sidecar = selfTestOriginPath path
        if not (File.Exists sidecar) then invalid "%s has no CI origin report %s" path sidecar
        let sidecarBytes = File.ReadAllBytes sidecar
        let bytes = File.ReadAllBytes path
        verifySelfTestBytes plan expected path bytes sidecar sidecarBytes
        bytes, sidecarBytes

    let selfTestDigestProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-digest-")
        let root = directory.FullName
        let run: TrxCounters.RunOrigin = { Commit = "1111111111111111111111111111111111111111"; RunId = 7L; Attempt = 2L }
        try
            let plan = Text.Encoding.UTF8.GetBytes """["control"]"""
            let path = Path.Combine(root, "selftest.json")
            File.WriteAllText(path, """{"schema":1,"cases":[{"name":"control","passed":true}]}""")
            writeSelfTestOrigin path run "guards" "linux-x64"

            let verify () = verifySelfTest plan run path |> ignore
            let clean = verdict verify
            // Whitespace is valid JSON with identical case results, but changes the attested bytes.
            File.AppendAllText(path, "\n")
            let changed = verdict verify
            let passed = clean = Ok () && changed = Error(selfTestDigestError path (selfTestOriginPath path))
            "evidence-clauses.self-test-digest", passed, sprintf "recorded report: %A; changed bytes: %A" clean changed
        finally
            directory.Delete(true)

    let private receiptFile = "clauses.check.json"

    let private verifyBoundReceipt (read: string -> byte[]) (loadPlans: string -> Plans) =
        use receipt = JsonDocument.Parse(ReadOnlyMemory<byte>(read receiptFile), JsonDocumentOptions(AllowDuplicateProperties = false))
        let origin = TrxCounters.parseRun receiptFile receipt.RootElement
        let plans = loadPlans origin.Commit
        verifyReceipt receiptFile receipt.RootElement (readJsonBytes plans.Clauses parsePlan)
        verifySelfTestBytes plans.SelfTests origin "selftest.json" (read "selftest.json") selfTestOriginFile (read selfTestOriginFile)
        readJsonBytes plans.CountThresholds (fun plan -> readJsonBytes (read "counts.json") (verifyCounts origin plan))
        let expected = readJsonBytes plans.Smoke parseSmokePlan
        for rid in TrxCounters.tier1Rids do
            let path = sprintf "smoke.%s.json" rid
            readJsonBytes (read path) (verifySmoke path rid expected)
        origin

    let private fixtureReportKeys =
        [ for job, rid in [ "tier1", "win-x64"; "tier1", "linux-x64"; "tier1", "osx-arm64"; "egress-deny", "linux-x64" ] do
              for suite in [ "test/codec"; "test/host"; "test-aot/jit"; "test-aot/aot" ] do
                  yield job, rid, suite ]

    let reportMatrixProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-clause-matrix-")
        let run: TrxCounters.RunOrigin = { Commit = String('1', 40); RunId = 7L; Attempt = 2L }
        try
            let writeReport path index project summaryOutcome executed total =
                File.WriteAllText(path, sprintf """<TestRun id="r%d" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions><UnitTest id="t"><Execution id="e"/><TestMethod codeBase="/test/%s.dll" className="%s.SampleTests" name="Test"/></UnitTest></TestDefinitions><Results><UnitTestResult testId="t" executionId="e" outcome="Passed"/></Results><ResultSummary outcome="%s"><Counters total="%d" executed="%d" passed="1" failed="0"/></ResultSummary></TestRun>""" index project project summaryOutcome total executed)
            let files =
                fixtureReportKeys
                |> List.mapi (fun index (job, rid, suite) ->
                    let folder = Path.Combine(directory.FullName, job, rid, suite)
                    Directory.CreateDirectory folder |> ignore
                    let path = reportPath folder
                    let project = suiteProjects[suite]
                    writeReport path index project "Completed" 1 1
                    writeOrigin (Path.Combine(folder, TrxCounters.ciOriginFile)) run job rid suite (TrxCounters.sha256File path)
                    path)
                |> List.toArray

            let check paths = verdict (fun () ->
                let origin, reports = readMatrix paths
                if origin <> run then invalid "fixture run differs"
                for path, (_, rid, suite), digest in reports do
                    readTrx path digest rid suiteProjects[suite] ignore)

            let control = check files = Ok ()
            let missingTier = check (Array.skip 1 files) = Error "missing expected CI reports: tier1/win-x64/test/codec"
            let missingEgress = check (Array.take (files.Length - 1) files) = Error "missing expected CI reports: egress-deny/linux-x64/test-aot/aot"
            let path = files[0]
            let sidecar = Path.Combine(Path.GetDirectoryName path, TrxCounters.ciOriginFile)
            let digest = TrxCounters.sha256File path
            writeOrigin sidecar { run with Attempt = 3L } "tier1" "win-x64" "test/codec" digest
            let mixed = check files = Error(sprintf "%s belongs to a different CI commit, run or attempt" files[1])
            writeOrigin sidecar run "tier1" "win-x64" "test/codec" "not-a-digest"
            let malformed = check files = Error "sha256 must be a lowercase SHA-256 digest"
            writeOrigin sidecar run "tier1" "win-x64" "test/codec" (TrxCounters.sha256File files[1])
            let repeatedDigest = check files = Error(sprintf "%s repeats a CI report digest" files[1])
            writeOrigin sidecar run "tier1" "win-x64" "test/codec" digest
            let duplicate = check (Array.append files [| path |]) = Error(sprintf "%s duplicates CI report tier1/win-x64/test/codec" path)
            let otherSidecar = Path.Combine(Path.GetDirectoryName files[1], TrxCounters.ciOriginFile)
            let firstOrigin = File.ReadAllBytes sidecar
            let otherOrigin = File.ReadAllBytes otherSidecar
            File.WriteAllBytes(sidecar, otherOrigin)
            File.WriteAllBytes(otherSidecar, firstOrigin)
            let swappedSidecars = check files = Error(sprintf "%s does not match its CI SHA-256 digest" path)
            File.WriteAllBytes(sidecar, firstOrigin)
            File.WriteAllBytes(otherSidecar, otherOrigin)
            File.AppendAllText(path, "\n")
            let substituted = check files = Error(sprintf "%s does not match its CI SHA-256 digest" path)
            let missingFqn =
                let currentDigest = TrxCounters.sha256File path
                let result = verdict (fun () -> requireMappedTests path currentDigest "win-x64" "Ghcp.CodecTests" [ "Ghcp.CodecTests.SampleTests.Missing" ])
                result = Error(sprintf "%s does not contain passing results for Ghcp.CodecTests.SampleTests.Missing" path)
            writeReport path 0 "Ghcp.CodecTests" "Completed" 1 2
            writeOrigin sidecar run "tier1" "win-x64" "test/codec" (TrxCounters.sha256File path)
            let forgedCounters = check files = Error(sprintf "%s: Counters total=2 does not match 1 UnitTestResult elements" path)
            writeReport path 0 "Ghcp.CodecTests" "Aborted" 1 1
            writeOrigin sidecar run "tier1" "win-x64" "test/codec" (TrxCounters.sha256File path)
            let aborted = check files = Error(sprintf "%s: ResultSummary outcome is Aborted, not Completed" path)
            writeReport path 0 "Ghcp.CodecTests" "Completed" 0 1
            writeOrigin sidecar run "tier1" "win-x64" "test/codec" (TrxCounters.sha256File path)
            let executedMismatch =
                check files = Error(sprintf "%s: Counters executed=0 does not match passed=1, so the run was aborted" path)
            let passed = control && missingTier && missingEgress && mixed && malformed && repeatedDigest && duplicate
                         && swappedSidecars && substituted && missingFqn && forgedCounters && aborted && executedMismatch
            "evidence-clauses.trx-provenance", passed,
            "the complete matrix passes; missing suites or tests, wrong digests, mixed attempts, forged counters and aborted runs fail"
        finally
            directory.Delete(true)

    let receiptProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-clause-receipt-")
        let root = directory.FullName
        let run: TrxCounters.RunOrigin = { Commit = String('1', 40); RunId = 7L; Attempt = 2L }
        try
            let evidence = CaseResults.evidenceDirectory root
            Directory.CreateDirectory evidence |> ignore
            let file name = Path.Combine(evidence, name)
            File.WriteAllText(file "clauses.json", """[{"clause":"test","testFqn":"Fixture.Test"},{"clause":"command-only","command":"example"}]""")
            File.WriteAllText(file "selftest-expected.json", """["control"]""")
            File.WriteAllText(file "smoke-expected.json", """["control","m365 token unavailable off Windows"]""")
            let path = file "selftest.json"
            File.WriteAllText(path, """{"schema":1,"cases":[{"name":"control","passed":true}]}""")
            writeSelfTestOrigin path run "guards" "linux-x64"

            let command = {| clause = "command-only"; command = "example" |}
            let test = {| clause = "test"; testFqn = "Fixture.Test"; outcome = "Passed" |}
            let reports = fixtureReportKeys |> List.mapi (fun i (job, rid, suite) -> {| job = job; rid = rid; suite = suite; sha256 = sprintf "%064x" (i + 1) |})
            let rules = [| for i in 1 .. 21 -> {| ``class`` = sprintf "Case%d" i; project = "SampleTests"; threshold = i + 1 |} |]
            let fixtureRids = [ "win-x64"; "linux-x64"; "osx-arm64" ]
            let writeCounts = TrxCounters.writeJson (file "counts.json")
            let rows =
                [| for rule in rules do
                       for rid in fixtureRids ->
                           {| ``class`` = rule.``class``; project = rule.project; rid = rid; commit = run.Commit; runId = 7L; runAttempt = 2L
                              passed = rule.threshold; failed = 0; total = rule.threshold; threshold = rule.threshold |} |]
            TrxCounters.writeJson (file "count-thresholds.json") rules
            writeCounts rows
            let smokeCases rid =
                [ yield "control", "pass"
                  if rid <> "win-x64" then yield "m365 token unavailable off Windows", "pass" ]
            let writeSmoke target rid ok cases =
                TrxCounters.writeJson (file (sprintf "smoke.%s.json" target))
                    {| schema_version = 1; rid = rid; ok = ok
                       checks = [| for name, status in cases -> {| name = name; status = status; detail = "fixture" |} |] |}
            for rid in fixtureRids do writeSmoke rid rid true (smokeCases rid)

            let read name = File.ReadAllBytes(file name)
            let plans = readPlans read
            let verify () = verifyBoundReceipt read (fun _ -> plans) |> ignore
            let checkWithReports runId attempt entries commands reportRows =
                TrxCounters.writeJson (file receiptFile)
                    {| commit = run.Commit; runId = runId; runAttempt = attempt; entries = entries; commands = commands; reports = reportRows |}
                verdict verify
            let check runId attempt entries commands = checkWithReports runId attempt entries commands reports

            let control = check 7L 2L [ test ] [ command ] = Ok ()
            let rejects runId attempt entries commands = check runId attempt entries commands |> Result.isError
            let invalidProvenance = rejects 0L 2L [ test ] [ command ] && rejects 7L 0L [ test ] [ command ]
            let wrongRun = rejects 8L 2L [ test ] [ command ] && rejects 7L 3L [ test ] [ command ]
            let wrongMappings =
                rejects 7L 2L [] [ command ]
                && rejects 7L 2L [ test; test ] [ command ]
                && rejects 7L 2L [ test; {| test with testFqn = "Fixture.Extra" |} ] [ command ]
                && rejects 7L 2L [ {| test with outcome = "Skipped" |} ] [ command ]
                && rejects 7L 2L [ test ] []
                && rejects 7L 2L [ test ] [ command; command ]
            let firstReport = List.head reports
            let otherReports = List.tail reports
            let rejectsReports data = checkWithReports 7L 2L [ test ] [ command ] data |> Result.isError
            let wrongReports =
                rejectsReports otherReports
                && rejectsReports (firstReport :: reports)
                && rejectsReports ({| firstReport with sha256 = (List.head otherReports).sha256 |} :: otherReports)
                && rejectsReports ({| firstReport with sha256 = "bad" |} :: otherReports)
                && rejectsReports ({| firstReport with job = "unknown" |} :: otherReports)
            let restored = check 7L 2L [ test ] [ command ] = Ok ()
            let rejectsCounts data = writeCounts data; verdict verify |> Result.isError
            let replaceFirst row = Array.append [| row |] (Array.skip 1 rows)
            let first = rows[0]
            let wrongCounts =
                rejectsCounts (Array.skip 1 rows)
                && rejectsCounts (Array.append rows [| first |])
                && rejectsCounts (replaceFirst {| first with ``class`` = "Extra" |})
                && rejectsCounts (replaceFirst {| first with commit = String('2', 40) |})
                && rejectsCounts (replaceFirst {| first with runId = 8L |})
                && rejectsCounts (replaceFirst {| first with runAttempt = 3L |})
                && rejectsCounts (replaceFirst {| first with threshold = first.threshold - 1 |})
                && rejectsCounts (replaceFirst {| first with passed = 1; total = 1 |})
                && rejectsCounts (replaceFirst {| first with failed = 1; total = first.passed + 1 |})
                && rejectsCounts (replaceFirst {| first with total = first.passed + 1 |})
            writeCounts rows
            let rejectsSmoke rid reportRid ok cases =
                writeSmoke rid reportRid ok cases
                let rejected = verdict verify |> Result.isError
                writeSmoke rid rid true (smokeCases rid)
                rejected
            let missingSmoke =
                fixtureRids |> List.forall (fun rid ->
                    File.Delete(file (sprintf "smoke.%s.json" rid))
                    let rejected = verdict verify |> Result.isError
                    writeSmoke rid rid true (smokeCases rid)
                    rejected)
            let rid = "linux-x64"
            let wrongSmoke =
                rejectsSmoke rid rid true [ ("control", "pass") ]
                && rejectsSmoke rid rid true (("extra", "fail") :: smokeCases rid)
                && rejectsSmoke rid rid true (("control", "pass") :: smokeCases rid)
                && rejectsSmoke rid "osx-arm64" true (smokeCases rid)
                && rejectsSmoke rid rid false (smokeCases rid)
                && rejectsSmoke "win-x64" "win-x64" true [ ("m365 token unavailable off Windows", "pass") ]
            let cleanAgain = verdict verify = Ok ()
            File.WriteAllText(path, """{"schema":1,"cases":[{"name":"control","passed":true},{"name":"extra","passed":false}]}""")
            writeSelfTestOrigin path run "guards" "linux-x64"
            let failingGuard = verdict verify = Error "selftest.json reports failed case extra"
            let passed = control && invalidProvenance && wrongRun && wrongMappings && wrongReports && restored
                         && wrongCounts && missingSmoke && wrongSmoke && cleanAgain && failingGuard
            "evidence-clauses.receipt", passed, "the receipt binds exact mappings, report digests, passing filtered counts and tier-1 smoke"
        finally
            directory.Delete(true)

    let private execute action =
        try
            action ()
            0
        with
        | error when isEvidenceError error ->
            eprintfn "FAIL evidence-clauses: %s" error.Message
            1

    let verify root =
        execute (fun () ->
            let head = Repo.headSha root
            let read = readCommittedArtifact root [] head
            let origin = verifyBoundReceipt read (requireEvidenceCode root head)

            let regenerate = readJsonBytes (read "probes/regenerate.json") regenerateReport
            match regenerateErrors origin.Commit regenerate with
            | [] -> ()
            | errors -> invalid "probes/regenerate.json: %s" (String.concat "; " errors)

            printfn "PASS evidence-clauses: receipt verified for CI run %d attempt %d; only evidence paths have changed since %s"
                origin.RunId origin.Attempt origin.Commit)

    let run root trxDirectory =
        execute (fun () ->
            let evidenceDirectory = CaseResults.evidenceDirectory root
            let files = Directory.GetFiles(trxDirectory, "*.trx", SearchOption.AllDirectories) |> Array.sort
            let origin, reports = readMatrix files
            let plans = requireEvidenceCode root (Repo.headSha root) origin.Commit
            let tests, commands = readJsonBytes plans.Clauses parsePlan
            let projectTests = testsByProject tests

            for path, (_, rid, suite), digest in reports do
                let project = suiteProjects[suite]
                requireMappedTests path digest rid project (projectTests |> Map.tryFind project |> Option.defaultValue Seq.empty)

            let selfTest, selfTestOrigin =
                match Directory.GetFiles(trxDirectory, "selftest.json", SearchOption.AllDirectories) with
                | [| path |] -> verifySelfTest plans.SelfTests origin path
                | paths -> invalid "expected one selftest.json for CI run %d in %s, found %d" origin.RunId trxDirectory paths.Length

            let entries =
                [| for clause, fqn in tests -> {| clause = clause; testFqn = fqn; outcome = "Passed" |} |]
            // Other commands have their own evidence; TRX can attest only test outcomes.
            let commandMappings = [| for clause, command in commands -> {| clause = clause; command = command |} |]
            let reportSummary = [| for _, (job, rid, suite), digest in reports -> {| job = job; rid = rid; suite = suite; sha256 = digest |} |]
            File.WriteAllBytes(Path.Combine(evidenceDirectory, "selftest.json"), selfTest)
            File.WriteAllBytes(Path.Combine(evidenceDirectory, selfTestOriginFile), selfTestOrigin)
            TrxCounters.writeJson (Path.Combine(evidenceDirectory, receiptFile))
                {| commit = origin.Commit; runId = origin.RunId; runAttempt = origin.Attempt
                   entries = entries; commands = commandMappings; reports = reportSummary |}
            printfn "PASS evidence-clauses: %d test mappings from CI run %d attempt %d on %s; %d command mappings listed"
                entries.Length origin.RunId origin.Attempt origin.Commit commandMappings.Length)
