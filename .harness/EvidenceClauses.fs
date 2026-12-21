namespace Ghcp.Harness

module EvidenceClauses =

    open System
    open System.Collections.Generic
    open System.IO
    open System.IO.Enumeration
    open System.Security.Cryptography
    open System.Text.Json
    open System.Xml

    let private trxFile = "tests.trx"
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

    let trxSwitches = [ "--report-trx"; "--report-trx-filename"; trxFile ]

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

    let private requireEvidenceOnlyCommits root commit =
        requireCodeAncestor root commit
        requireEvidencePaths root [] commit "HEAD"

    let private planChangedError commit = sprintf "clauses.json or selftest-expected.json differs from CI code commit %s" commit

    let private requireCodePlans root environment commit checkHead =
        let result =
            Proc.runCapture root environment (Some(TimeSpan.FromSeconds 30.0)) "git"
                ([ "diff"; "--quiet"; "--no-renames"; "--ignore-submodules=none"; "--end-of-options"; commit ]
                 @ (if checkHead then [ "HEAD" ] else [])
                 @ [ "--"; ":(top,literal)docs/evidence/0007a-canonical-ir-chat-translation/clauses.json"
                     ":(top,literal)docs/evidence/0007a-canonical-ir-chat-translation/selftest-expected.json" ])

        match result.ExitCode with
        | 0 -> ()
        | 1 -> invalid "%s" (planChangedError commit)
        | code -> invalid "git diff could not check plans against %s (exit %d): %s" commit code result.Stderr

    let private requireEvidenceCode root commit =
        requireEvidenceOnlyCommits root commit
        for name in [ "clauses.json"; "selftest-expected.json" ] do
            let objectName = commit + ":" + CaseResults.evidenceRelativeDirectory + "/" + name
            if (Proc.runCaptureIn root "git" [ "cat-file"; "-e"; "--end-of-options"; objectName ]).ExitCode <> 0 then
                invalid "%s was not committed in CI code commit %s" name commit
        requireCodePlans root [] commit true
        requireCodePlans root [] commit false

    let private verdict action =
        try
            action ()
            Ok ()
        with
        | :? InvalidDataException as error -> Error error.Message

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
            write "docs/evidence/baseline.json"
            let planPath = Path.Combine(CaseResults.evidenceRelativeDirectory, "clauses.json")
            write planPath
            commit "baseline"
            write "docs/evidence/file with spaces.json"
            write "docs/design.md"
            write "goals/0007a-canonical-ir-chat-translation.md"
            write ".harness/evidence-frozen.txt"
            File.WriteAllText(Path.Combine(tree, planPath), "changed plan\n")
            commit "allowed paths"
            write "src/forbidden.cs"
            commit "outside path"
            File.Delete(Path.Combine(tree, "docs/design.md"))
            write "docs/design.md/forbidden.md"
            commit "descendant of allowed file"

            let diff before after = verdict (fun () -> requireEvidencePaths tree environment before after)
            let rejects before after = diff before after = Error(nonEvidencePathError before after)
            let plan baseRevision target = verdict (fun () -> requireCodePlans tree environment baseRevision target)
            let pinnedPlan = plan "HEAD~2" true = Ok () && plan "HEAD~3" true = Error(planChangedError "HEAD~3")
            let passed = diff "HEAD~3" "HEAD~2" = Ok () && rejects "HEAD~2" "HEAD~1" && rejects "HEAD~1" "HEAD" && pinnedPlan
            "evidence-clauses.path-outside", passed, "only evidence paths pass; source edits and descendants of allowed files fail"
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
        Path.Combine(artifacts, "test-trx", relativeSuite)

    /// Each test invocation gets a distinct folder so JIT, AOT and HostTests cannot clobber one another.
    let prepareReportDirectory root egressDirectory =
        let directory = reportDirectory root egressDirectory
        if Directory.Exists directory then
            Directory.Delete(directory, recursive = true)

        Directory.CreateDirectory directory |> ignore
        directory

    let reportPath (directory: string) = Path.Combine(directory, trxFile)

    let readCounters root egressDirectory = reportDirectory root egressDirectory |> reportPath |> TrxCounters.read

    let recordReportOrigin root directory (result: Proc.ProcessResult) =
        // Local reports are useful diagnostics, but cannot supply a CI code-commit attestation.
        let commit = Environment.GetEnvironmentVariable "GHCP_CI_CODE_COMMIT"

        if not (isNull commit) then
            let run = TrxCounters.ciRun root
            let report = reportPath directory
            if result.ExitCode = 0 then
                if not (File.Exists report) then invalid "successful CI test run did not publish TRX: %s" directory
                let job = Environment.GetEnvironmentVariable "GITHUB_JOB"
                let rid = Host.hostRuntimeIdentifier ()
                let baseDirectory = Path.Combine(root, "artifacts", "test-trx")
                let fullPath = Path.GetFullPath directory

                match expectedReports |> List.tryFind (fun (expectedJob, expectedRid, suite) ->
                    job = expectedJob && rid = expectedRid && Path.GetFullPath(Path.Combine(baseDirectory, suite)) = fullPath) with
                | Some (_, _, suite) ->
                    writeOrigin (Path.Combine(directory, TrxCounters.ciOriginFile)) run job rid suite (TrxCounters.sha256File report)
                | None -> invalid "unexpected CI job, RID or suite: %s/%s/%s" job rid directory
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

            let job = Environment.GetEnvironmentVariable "GITHUB_JOB"
            if job <> "guards" then
                invalid "unexpected GITHUB_JOB %s for CI self-test report %s" job path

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

    let private readPlan evidenceDirectory =
        TrxCounters.readJson (Path.Combine(evidenceDirectory, "clauses.json")) parsePlan

    let private verifyReceipt path (tests: Set<string * string>, commands: Set<string * string>) =
        TrxCounters.readJson path (fun row ->
            if (row.EnumerateObject() |> Seq.length) <> 5 then invalid "%s has an unexpected receipt shape" path
            let run = TrxCounters.parseRun path row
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
            run)

    let private nonWindowsSkipped = set [ "Ghcp.CodecTests.Platform.WinRtAbiTests.ConstantsAgreeWithWinMetadata" ]

    let private readTrx (path: string) digest rid project (add: string -> unit) =
        let report = TrxCounters.readAttestedReport path digest
        let counters = report.Counters

        let mutable skipped = 0

        for result in report.Executed do
            TrxCounters.requireProject path project result
            let fqn = result.ClassName.FullName + "." + result.MethodName

            match result.Outcome with
            | "Passed" -> add fqn
            | "NotExecuted" when rid <> "win-x64" && nonWindowsSkipped.Contains fqn -> skipped <- skipped + 1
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

    let private parseOrigin path row =
        let run = TrxCounters.parseRun path row
        let key = TrxCounters.requiredString row "job", TrxCounters.requiredString row "rid", TrxCounters.requiredString row "suite"
        run, key, TrxCounters.parseDigest row

    let private readOrigin (trxPath: string) =
        let path = Path.Combine(Path.GetDirectoryName trxPath, TrxCounters.ciOriginFile)
        TrxCounters.readJson path (parseOrigin path)

    let private readMatrix (files: string array) =
        if files.Length = 0 then invalid "no TRX files found"
        let seen = HashSet<string * string * string>()
        let digests = HashSet<string>(StringComparer.Ordinal)
        let mutable commonRun = None
        let reports =
            [ for path in files do
                  let run, ((job, rid, suite) as key), digest = readOrigin path
                  match commonRun with
                  | None -> commonRun <- Some run
                  | Some expected when expected <> run -> invalid "%s belongs to a different CI commit, run or attempt" path
                  | _ -> ()

                  if not (List.contains key expectedReports) then invalid "%s has unexpected CI report key %s/%s/%s" path job rid suite
                  if not (seen.Add key) then invalid "%s duplicates CI report %s/%s/%s" path job rid suite
                  if not (digests.Add digest) then invalid "%s repeats a CI report digest" path
                  yield path, digest, rid, suiteProjects[suite] ]

        let missing =
            [ for ((job, rid, suite) as key) in expectedReports do
                  if not (seen.Contains key) then yield sprintf "%s/%s/%s" job rid suite ]

        if not missing.IsEmpty then invalid "missing expected CI reports: %s" (String.concat ", " missing)
        Option.get commonRun, reports

    let private selfTestDigestError path sidecar = sprintf "%s does not match the SHA-256 in %s" path sidecar

    let private verifySelfTest root (expected: TrxCounters.RunOrigin) path =
        let sidecar = selfTestOriginPath path
        if not (File.Exists sidecar) then invalid "%s has no CI origin report %s" path sidecar
        let sidecarBytes = File.ReadAllBytes sidecar
        use document = JsonDocument.Parse(ReadOnlyMemory<byte>(sidecarBytes), JsonDocumentOptions(AllowDuplicateProperties = false))
        let run, (job, rid, suite), digest = parseOrigin sidecar document.RootElement
        let origin = run.Commit, run.RunId, run.Attempt, job, rid, suite

        match selfTestOriginErrors expected.Commit expected.RunId expected.Attempt origin with
        | [] -> ()
        | errors -> invalid "%s: %s" path (String.concat "; " errors)

        let bytes = File.ReadAllBytes path
        if (SHA256.HashData bytes |> Convert.ToHexStringLower) <> digest then
            raise (InvalidDataException(selfTestDigestError path sidecar))

        CaseResults.verifySelfTests root path (ReadOnlyMemory<byte>(bytes))
        bytes, sidecarBytes

    let selfTestDigestProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-digest-")
        let root = directory.FullName
        let run: TrxCounters.RunOrigin = { Commit = "1111111111111111111111111111111111111111"; RunId = 7L; Attempt = 2L }
        try
            let expected = CaseResults.evidenceDirectory root
            Directory.CreateDirectory expected |> ignore
            File.WriteAllText(Path.Combine(expected, "selftest-expected.json"), """["control"]""")

            let path = Path.Combine(root, "selftest.json")
            File.WriteAllText(path, """{"schema":1,"cases":[{"name":"control","passed":true}]}""")
            writeSelfTestOrigin path run "guards" "linux-x64"

            let verify () = verifySelfTest root run path |> ignore
            let clean = verdict verify
            // Whitespace is valid JSON with identical case results, but changes the attested bytes.
            File.AppendAllText(path, "\n")
            let changed = verdict verify
            let passed = clean = Ok () && changed = Error(selfTestDigestError path (selfTestOriginPath path))
            "evidence-clauses.self-test-digest", passed, sprintf "recorded report: %A; changed bytes: %A" clean changed
        finally
            directory.Delete(true)

    let private receiptPath (directory: string) = Path.Combine(directory, "clauses.check.json")

    let private verifyBoundReceipt root evidenceDirectory =
        let origin = verifyReceipt (receiptPath evidenceDirectory) (readPlan evidenceDirectory)
        verifySelfTest root origin (Path.Combine(evidenceDirectory, "selftest.json")) |> ignore
        origin

    let reportMatrixProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-clause-matrix-")
        let run: TrxCounters.RunOrigin = { Commit = String('1', 40); RunId = 7L; Attempt = 2L }
        try
            let fixtureReports =
                [ for job, rid in [ "tier1", "win-x64"; "tier1", "linux-x64"; "tier1", "osx-arm64"; "egress-deny", "linux-x64" ] do
                      for suite in [ "test/codec"; "test/host"; "test-aot/jit"; "test-aot/aot" ] do
                          yield job, rid, suite ]
            let files =
                fixtureReports
                |> List.mapi (fun index (job, rid, suite) ->
                    let folder = Path.Combine(directory.FullName, job, rid, suite)
                    Directory.CreateDirectory folder |> ignore
                    let path = reportPath folder
                    let project = suiteProjects[suite]
                    File.WriteAllText(path, sprintf """<TestRun id="r%d" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions><UnitTest id="t"><Execution id="e"/><TestMethod codeBase="/test/%s.dll" className="%s.SampleTests" name="Test"/></UnitTest></TestDefinitions><Results><UnitTestResult testId="t" executionId="e" outcome="Passed"/></Results><ResultSummary><Counters total="1" passed="1" failed="0"/></ResultSummary></TestRun>""" index project project)
                    writeOrigin (Path.Combine(folder, TrxCounters.ciOriginFile)) run job rid suite (TrxCounters.sha256File path)
                    path)
                |> List.toArray

            let check paths = verdict (fun () ->
                let origin, reports = readMatrix paths
                if origin <> run then invalid "fixture run differs"
                for path, digest, rid, project in reports do
                    readTrx path digest rid project ignore)

            let control = check files = Ok ()
            let missingTier = check (Array.skip 1 files) = Error "missing expected CI reports: tier1/win-x64/test/codec"
            let missingEgress = check (Array.take (files.Length - 1) files) = Error "missing expected CI reports: egress-deny/linux-x64/test-aot/aot"
            let path = files[0]
            let sidecar = Path.Combine(Path.GetDirectoryName path, TrxCounters.ciOriginFile)
            let digest = TrxCounters.sha256File path
            writeOrigin sidecar { run with Attempt = 3L } "tier1" "win-x64" "test/codec" digest
            let mixed = check files = Error(sprintf "%s belongs to a different CI commit, run or attempt" files[1])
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
            "evidence-clauses.trx-provenance", control && missingTier && missingEgress && mixed && duplicate && swappedSidecars && substituted && missingFqn,
            "the complete four-job matrix passes; missing suites or tests, duplicates, mixed attempts and substituted reports fail"
        finally
            directory.Delete(true)

    let receiptProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-clause-receipt-")
        let root = directory.FullName
        let run: TrxCounters.RunOrigin = { Commit = String('1', 40); RunId = 7L; Attempt = 2L }
        try
            let evidence = CaseResults.evidenceDirectory root
            Directory.CreateDirectory evidence |> ignore
            File.WriteAllText(Path.Combine(evidence, "clauses.json"), """[{"clause":"test","testFqn":"Fixture.Test"},{"clause":"command-only","command":"example"}]""")
            File.WriteAllText(Path.Combine(evidence, "selftest-expected.json"), """["control"]""")
            let path = Path.Combine(evidence, "selftest.json")
            File.WriteAllText(path, """{"schema":1,"cases":[{"name":"control","passed":true}]}""")
            writeSelfTestOrigin path run "guards" "linux-x64"

            let command = {| clause = "command-only"; command = "example" |}
            let test = {| clause = "test"; testFqn = "Fixture.Test"; outcome = "Passed" |}
            let check runId attempt entries commands =
                TrxCounters.writeJson (receiptPath evidence)
                    {| commit = run.Commit; runId = runId; runAttempt = attempt; entries = entries; commands = commands |}
                verdict (fun () -> verifyBoundReceipt root evidence |> ignore)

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
            File.WriteAllText(path, """{"schema":1,"cases":[{"name":"control","passed":true},{"name":"extra","passed":false}]}""")
            writeSelfTestOrigin path run "guards" "linux-x64"
            let failingGuard = check 7L 2L [ test ] [ command ] = Error(sprintf "%s reports failed case extra" path)
            "evidence-clauses.receipt", control && invalidProvenance && wrongRun && wrongMappings && failingGuard,
            "exact Passed test and command mappings are required, and the run/attempt must agree with the passing guard sidecar"
        finally
            directory.Delete(true)

    let private execute action =
        try
            action ()
            0
        with
        | error when (error :? InvalidDataException || error :? IOException || error :? JsonException || error :? XmlException
                      || error :? InvalidOperationException || error :? KeyNotFoundException || error :? FormatException) ->
            eprintfn "FAIL evidence-clauses: %s" error.Message
            1

    let verify root =
        execute (fun () ->
            let evidenceDirectory = CaseResults.evidenceDirectory root
            let origin = verifyBoundReceipt root evidenceDirectory
            requireEvidenceCode root origin.Commit

            let regeneratePath = Path.Combine(evidenceDirectory, "probes", "regenerate.json")
            let regenerate = TrxCounters.readJson regeneratePath regenerateReport
            match regenerateErrors origin.Commit regenerate with
            | [] -> ()
            | errors -> invalid "probes/regenerate.json: %s" (String.concat "; " errors)

            printfn "PASS evidence-clauses: receipt verified for CI run %d attempt %d; only evidence paths have changed since %s"
                origin.RunId origin.Attempt origin.Commit)

    let run root trxDirectory =
        execute (fun () ->
            let evidenceDirectory = CaseResults.evidenceDirectory root
            let tests, commands = readPlan evidenceDirectory
            let projectTests = testsByProject tests

            let files = Directory.GetFiles(trxDirectory, "*.trx", SearchOption.AllDirectories) |> Array.sort
            let origin, reports = readMatrix files
            requireEvidenceCode root origin.Commit

            for path, digest, rid, project in reports do
                requireMappedTests path digest rid project (projectTests |> Map.tryFind project |> Option.defaultValue Seq.empty)

            let selfTest, selfTestOrigin =
                match Directory.GetFiles(trxDirectory, "selftest.json", SearchOption.AllDirectories) with
                | [| path |] -> verifySelfTest root origin path
                | paths -> invalid "expected one selftest.json for CI run %d in %s, found %d" origin.RunId trxDirectory paths.Length

            let entries =
                [| for clause, fqn in tests -> {| clause = clause; testFqn = fqn; outcome = "Passed" |} |]
            // Other commands have their own evidence; TRX can attest only test outcomes.
            let commandMappings = [| for clause, command in commands -> {| clause = clause; command = command |} |]
            File.WriteAllBytes(Path.Combine(evidenceDirectory, "selftest.json"), selfTest)
            File.WriteAllBytes(Path.Combine(evidenceDirectory, selfTestOriginFile), selfTestOrigin)
            TrxCounters.writeJson (receiptPath evidenceDirectory)
                {| commit = origin.Commit; runId = origin.RunId; runAttempt = origin.Attempt; entries = entries; commands = commandMappings |}
            printfn "PASS evidence-clauses: %d test mappings from CI run %d attempt %d on %s; %d command mappings listed"
                entries.Length origin.RunId origin.Attempt origin.Commit commandMappings.Length)
