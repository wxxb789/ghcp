namespace Ghcp.Harness

module EvidenceClauses =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.Runtime.InteropServices
    open System.Security.Cryptography
    open System.Text.Json
    open System.Xml

    let private originFile = "ci-run.json"
    let private trxFile = "tests.trx"
    let private selfTestOriginFile = CaseResults.selfTestOriginFile
    let private pinnedReference = "ee0b3d56de8a8944e9e2e85ae8b0d37c8dafe75f"
    let private expectedSuites = [ "test/codec"; "test/host"; "test-aot/jit"; "test-aot/aot" ]

    let private suiteProjects =
        Map.ofList
            [ "test/codec", "Ghcp.CodecTests"
              "test/host", "Ghcp.HostTests"
              "test-aot/jit", "Ghcp.CodecTests"
              "test-aot/aot", "Ghcp.CodecTests" ]

    let trxSwitches = [ "--report-trx"; "--report-trx-filename"; trxFile ]

    let private invalid format = Printf.ksprintf (fun s -> raise (InvalidDataException s)) format

    let private sha40 (value: string) =
        if isNull value || value.Length <> 40 then
            false
        else
            try
                Convert.ToHexStringLower(Convert.FromHexString value) = value
            with :? FormatException ->
                false

    let private positiveNumber label (value: string) =
        match Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture) with
        | true, n when n > 0L -> n
        | _ -> invalid "missing or invalid %s" label

    let private requireCodeAncestor root commit =
        if not (sha40 commit)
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
            commit "baseline"
            write "docs/evidence/file with spaces.json"
            write "docs/design.md"
            write "goals/0007a-canonical-ir-chat-translation.md"
            write ".harness/evidence-frozen.txt"
            commit "allowed paths"
            write "src/forbidden.cs"
            commit "outside path"
            File.Delete(Path.Combine(tree, "docs/design.md"))
            write "docs/design.md/forbidden.md"
            commit "descendant of allowed file"

            let diff before after = verdict (fun () -> requireEvidencePaths tree environment before after)
            let rejects before after = diff before after = Error(nonEvidencePathError before after)
            let passed = diff "HEAD~3" "HEAD~2" = Ok () && rejects "HEAD~2" "HEAD~1" && rejects "HEAD~1" "HEAD"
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
        [ if not (sha40 commit) then yield "code commit is not a full SHA"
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

    let private writeJson path value =
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonSerializerOptions(WriteIndented = true)) + "\n")

    let private selfTestOriginPath (path: string) = Path.Combine(Path.GetDirectoryName(Path.GetFullPath path), selfTestOriginFile)

    let private writeSelfTestOrigin path (commit, runId, attempt, job, rid, suite) =
        use report = File.OpenRead path
        let digest = SHA256.HashData report |> Convert.ToHexStringLower
        writeJson (selfTestOriginPath path)
            {| commit = commit; runId = runId; runAttempt = attempt; job = job; rid = rid; suite = suite; sha256 = digest |}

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
            if Environment.GetEnvironmentVariable "GITHUB_ACTIONS" <> "true" then
                invalid "GHCP_CI_CODE_COMMIT is only set by the GitHub Actions test jobs"

            if File.Exists(reportPath directory) then
                let runId = Environment.GetEnvironmentVariable "GITHUB_RUN_ID" |> positiveNumber "GITHUB_RUN_ID"
                let attempt = Environment.GetEnvironmentVariable "GITHUB_RUN_ATTEMPT" |> positiveNumber "GITHUB_RUN_ATTEMPT"
                if not (sha40 commit) || Repo.headSha root <> commit then
                    invalid "test checkout does not match CI code commit %s" commit

                let rid = RuntimeInformation.RuntimeIdentifier

                if not (List.contains rid TrxCounters.tier1Rids) then
                    invalid "test host RID %s is not a tier 1 RID" rid

                let job =
                    match Environment.GetEnvironmentVariable "GITHUB_JOB" with
                    | value when not (String.IsNullOrWhiteSpace value) -> value
                    | _ -> invalid "GITHUB_JOB is not set for CI test report %s" directory

                if job <> "tier1" && job <> "egress-deny" then
                    invalid "unexpected GITHUB_JOB %s for CI test report %s" job directory

                if job = "egress-deny" && rid <> "linux-x64" then
                    invalid "egress-deny CI test report has RID %s" rid

                let suite =
                    let baseDirectory = Path.Combine(root, "artifacts", "test-trx")
                    let fullPath = Path.GetFullPath directory
                    expectedSuites
                    |> List.tryFind (fun name -> Path.GetFullPath(Path.Combine(baseDirectory, name)) = fullPath)
                    |> Option.defaultWith (fun () -> invalid "test report directory %s does not match a suite in %A" directory expectedSuites)

                writeJson
                    (Path.Combine(directory, originFile))
                    {| commit = commit
                       runId = runId
                       runAttempt = attempt
                       job = job
                       rid = rid
                       suite = suite |}
            elif result.ExitCode = 0 then
                invalid "successful CI test run did not publish TRX: %s" directory

        result

    let recordSelfTestOrigin root path =
        let commit = Environment.GetEnvironmentVariable "GHCP_CI_CODE_COMMIT"

        if not (isNull commit) then
            if Environment.GetEnvironmentVariable "GITHUB_ACTIONS" <> "true" then
                invalid "GHCP_CI_CODE_COMMIT is only set by the GitHub Actions guard job"

            if not (File.Exists path) then
                invalid "self-test report was not written: %s" path

            let runId = Environment.GetEnvironmentVariable "GITHUB_RUN_ID" |> positiveNumber "GITHUB_RUN_ID"
            let attempt = Environment.GetEnvironmentVariable "GITHUB_RUN_ATTEMPT" |> positiveNumber "GITHUB_RUN_ATTEMPT"

            if not (sha40 commit) || Repo.headSha root <> commit then
                invalid "guard checkout does not match CI code commit %s" commit

            let rid = RuntimeInformation.RuntimeIdentifier

            if not (List.contains rid TrxCounters.tier1Rids) then
                invalid "guard host RID %s is not a tier 1 RID" rid

            let job =
                match Environment.GetEnvironmentVariable "GITHUB_JOB" with
                | value when not (String.IsNullOrWhiteSpace value) -> value
                | _ -> invalid "GITHUB_JOB is not set for CI self-test report %s" path

            if job <> "guards" then
                invalid "unexpected GITHUB_JOB %s for CI self-test report %s" job path

            writeSelfTestOrigin path (commit, runId, attempt, job, rid, "self-test")

    let verify root =
        try
            let evidenceDirectory = CaseResults.evidenceDirectory root
            let path = Path.Combine(evidenceDirectory, "clauses.check.json")
            use stream = File.OpenRead path
            use doc = JsonDocument.Parse stream
            let commit = jsonString doc.RootElement "commit" |> Option.defaultWith (fun () -> invalid "%s has no commit" path)
            requireEvidenceOnlyCommits root commit

            let regeneratePath = Path.Combine(evidenceDirectory, "probes", "regenerate.json")
            use regenerateStream = File.OpenRead regeneratePath
            use regenerateDocument = JsonDocument.Parse regenerateStream
            let report = regenerateReport regenerateDocument.RootElement
            match regenerateErrors commit report with
            | [] -> ()
            | errors -> invalid "probes/regenerate.json: %s" (String.concat "; " errors)

            printfn "PASS evidence-clauses: only evidence paths have changed since %s" commit
            0
        with
        | error when (error :? InvalidDataException) || (error :? IOException) || (error :? JsonException) || (error :? InvalidOperationException) ->
            eprintfn "FAIL evidence-clauses: %s" error.Message
            1

    let private readPlan evidenceDirectory =
        use stream = File.OpenRead(Path.Combine(evidenceDirectory, "clauses.json"))
        use doc = JsonDocument.Parse stream
        let seen = HashSet<string * Choice<string, string>>()

        [ for row in doc.RootElement.EnumerateArray() do
              if (row.EnumerateObject() |> Seq.length) <> 2 then
                  invalid "a clause entry must have exactly two properties"

              match jsonString row "clause", jsonString row "testFqn", jsonString row "command" with
              | Some clause, Some test, None when seen.Add((clause, Choice1Of2 test)) -> yield clause, test
              | Some clause, None, Some command when seen.Add((clause, Choice2Of2 command)) -> ()
              | _ -> invalid "the clause map must have distinct entries naming either one test FQN or one command" ]
        |> function
            | [] -> invalid "the clause map does not name any test FQNs"
            | tests -> tests

    let private readTrx (path: string) (project: string) (add: string -> string -> unit) =
        let report = TrxCounters.readReport path
        let counters = report.Counters

        if counters.Failed <> 0 || counters.Passed <> counters.Total || counters.Total <= 0 then
            invalid "%s is not a fully passing report" path

        if report.Executed.Length = 0 then invalid "%s has no UnitTestResults" path

        for result in report.Executed do
            TrxCounters.requireProject path project result
            let fqn = result.ClassName.FullName + "." + result.MethodName

            if result.Outcome <> "Passed" then invalid "%s has a non-Passed result %s (%s)" path fqn result.Outcome
            add fqn result.Outcome

    let private parseOrigin path (row: JsonElement) =
        let commit = jsonString row "commit" |> Option.defaultWith (fun () -> invalid "%s has no commit" path)
        let runId = row.GetProperty("runId").GetInt64()
        let attempt = row.GetProperty("runAttempt").GetInt64()
        let job = jsonString row "job" |> Option.defaultWith (fun () -> invalid "%s has no job" path)
        let rid = jsonString row "rid" |> Option.defaultWith (fun () -> invalid "%s has no rid" path)
        let suite = jsonString row "suite" |> Option.defaultWith (fun () -> invalid "%s has no suite" path)
        if not (sha40 commit) || runId <= 0L || attempt <= 0L then invalid "%s has invalid CI provenance" path
        commit, runId, attempt, job, rid, suite

    let private readOriginFile path parse =
        use stream = File.OpenRead path
        use document = JsonDocument.Parse stream
        parse document.RootElement

    let private readOrigin (trxPath: string) =
        let path = Path.Combine(Path.GetDirectoryName trxPath, originFile)
        let commit, runId, attempt, job, rid, suite = readOriginFile path (parseOrigin path)
        if job <> "tier1" && job <> "egress-deny" then invalid "%s belongs to unexpected CI job %s" path job
        commit, runId, attempt, job, rid, suite

    let private selfTestDigestError path sidecar = sprintf "%s does not match the SHA-256 in %s" path sidecar

    let private verifySelfTest root (commit, runId, attempt) path =
        let sidecar = selfTestOriginPath path
        if not (File.Exists sidecar) then invalid "%s has no CI origin report %s" path sidecar
        let origin, digest =
            readOriginFile sidecar (fun row ->
                let digest = jsonString row "sha256" |> Option.defaultWith (fun () -> invalid "%s has no sha256" sidecar)
                parseOrigin sidecar row, digest)

        match selfTestOriginErrors commit runId attempt origin with
        | [] -> ()
        | errors -> invalid "%s: %s" path (String.concat "; " errors)

        let bytes = File.ReadAllBytes path
        if (SHA256.HashData bytes |> Convert.ToHexStringLower) <> digest then
            raise (InvalidDataException(selfTestDigestError path sidecar))

        CaseResults.verifySelfTests root path (ReadOnlyMemory<byte>(bytes))

    let selfTestDigestProof () =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-digest-")
        let root = directory.FullName
        let commit = "1111111111111111111111111111111111111111"
        try
            let expected = CaseResults.evidenceDirectory root
            Directory.CreateDirectory expected |> ignore
            File.WriteAllText(Path.Combine(expected, "selftest-expected.json"), """["control"]""")

            let path = Path.Combine(root, "selftest.json")
            File.WriteAllText(path, """{"schema":1,"cases":[{"name":"control","passed":true}]}""")
            writeSelfTestOrigin path (commit, 7L, 2L, "guards", "linux-x64", "self-test")

            let verify () = verifySelfTest root (commit, 7L, 2L) path
            let clean = verdict verify
            // Whitespace is valid JSON with identical case results, but changes the attested bytes.
            File.AppendAllText(path, "\n")
            let changed = verdict verify
            let passed = clean = Ok () && changed = Error(selfTestDigestError path (selfTestOriginPath path))
            "evidence-clauses.self-test-digest", passed, sprintf "recorded report: %A; changed bytes: %A" clean changed
        finally
            directory.Delete(true)

    let run root trxDirectory =
        try
            let evidenceDirectory = CaseResults.evidenceDirectory root
            let plan = readPlan evidenceDirectory
            let outcomes = Dictionary<string, bool>(StringComparer.Ordinal)
            let requested = HashSet<string>(List.map snd plan, StringComparer.Ordinal)

            let add fqn outcome =
                if requested.Contains fqn then
                    let passed = outcome = "Passed"
                    match outcomes.TryGetValue fqn with
                    | true, previous -> outcomes[fqn] <- previous && passed
                    | _ -> outcomes.Add(fqn, passed)

            let files = Directory.GetFiles(trxDirectory, "*.trx", SearchOption.AllDirectories) |> Array.sort
            if files.Length = 0 then invalid "no TRX files in %s" trxDirectory

            let reports =
                [ for path in files do
                      let commit, runId, attempt, job, rid, suite = readOrigin path

                      if not (List.contains rid TrxCounters.tier1Rids) then
                          invalid "%s belongs to unexpected RID %s" path rid

                      if job = "egress-deny" && rid <> "linux-x64" then
                          invalid "%s belongs to unexpected egress-deny RID %s" path rid

                      if not (Map.containsKey suite suiteProjects) then
                          invalid "%s belongs to unexpected suite %s" path suite

                      yield path, commit, runId, attempt, job, rid, suite ]

            let commit, runId, attempt =
                match reports with
                | (_, commit, runId, attempt, _, _, _) :: _ -> commit, runId, attempt
                | [] -> invalid "no TRX reports in %s" trxDirectory

            for path, reportCommit, reportRun, reportAttempt, _, _, _ in reports do
                if (reportCommit, reportRun, reportAttempt) <> (commit, runId, attempt) then
                    invalid "%s belongs to a different CI commit, run or attempt" path

            requireEvidenceOnlyCommits root commit

            let pairs = reports |> List.map (fun (_, _, _, _, job, rid, suite) -> job, rid, suite)
            let seen = Set.ofList pairs

            if seen.Count <> pairs.Length then
                invalid "%d TRX reports contain duplicate job/RID/suite triples" (pairs.Length - seen.Count)

            let missing =
                [ for rid in TrxCounters.tier1Rids do
                      for suite in expectedSuites do
                          if not (seen.Contains(("tier1", rid, suite))) then
                              yield sprintf "%s %s" rid suite ]

            if not missing.IsEmpty then
                invalid "missing expected CI reports: %s" (String.concat ", " missing)

            for path, _, _, _, _, _, suite in reports do
                readTrx path suiteProjects[suite] add

            let selfTests = Directory.GetFiles(trxDirectory, "selftest.json", SearchOption.AllDirectories)
            if selfTests.Length = 0 then invalid "no selftest.json from CI run %d in %s" runId trxDirectory
            for path in selfTests do
                verifySelfTest root (commit, runId, attempt) path

            let unresolved =
                [ for clause, fqn in plan do
                      match outcomes.TryGetValue fqn with
                      | true, true -> ()
                      | true, false -> yield sprintf "%s: %s has a non-Passed result" clause fqn
                      | _ -> yield sprintf "%s: %s is missing from TRX" clause fqn ]

            if not unresolved.IsEmpty then invalid "%s" (String.Join(Environment.NewLine, unresolved))

            let entries =
                [| for clause, fqn in plan -> {| clause = clause; testFqn = fqn; outcome = "Passed" |} |]

            let output = Path.Combine(evidenceDirectory, "clauses.check.json")
            writeJson output {| commit = commit; runId = runId; entries = entries |}
            printfn "PASS evidence-clauses: %d test mappings from CI run %d on %s" entries.Length runId commit
            0
        with
        | :? InvalidDataException as error -> eprintfn "FAIL evidence-clauses: %s" error.Message; 1
        | :? IOException as error -> eprintfn "FAIL evidence-clauses: %s" error.Message; 1
        | :? JsonException as error -> eprintfn "FAIL evidence-clauses: %s" error.Message; 1
        | :? XmlException as error -> eprintfn "FAIL evidence-clauses: %s" error.Message; 1
        | :? InvalidOperationException as error -> eprintfn "FAIL evidence-clauses: %s" error.Message; 1
        | :? KeyNotFoundException as error -> eprintfn "FAIL evidence-clauses: %s" error.Message; 1
        | :? FormatException as error -> eprintfn "FAIL evidence-clauses: %s" error.Message; 1
