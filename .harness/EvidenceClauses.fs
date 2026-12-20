namespace Ghcp.Harness

module EvidenceClauses =

    open System
    open System.Collections.Generic
    open System.Globalization
    open System.IO
    open System.Text.Json
    open System.Xml
    open System.Xml.Linq

    let private originFile = "ci-run.json"
    let private trxFile = "tests.trx"
    let private trxNs = TrxCounters.ns

    let trxSwitches = [ "--report-trx"; "--report-trx-filename"; trxFile ]

    let private invalid format = Printf.ksprintf (fun s -> raise (InvalidDataException s)) format

    let private sha40 (value: string) =
        not (isNull value) && value.Length = 40 && Seq.forall (fun c -> ('0' <= c && c <= '9') || ('a' <= c && c <= 'f')) value

    let private positiveNumber label (value: string) =
        match Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture) with
        | true, n when n > 0L -> n
        | _ -> invalid "missing or invalid %s" label

    let private git root args = (Proc.runCaptureIn root "git" args).ExitCode

    let private requireCodeAncestor root commit =
        if not (sha40 commit) || git root [ "merge-base"; "--is-ancestor"; commit; "HEAD" ] <> 0 then
            invalid "CI code commit %s is not a full SHA that is an ancestor of HEAD" commit

    let private checkPaths (records: string) =
        let mutable start = 0
        for index = 0 to records.Length - 1 do
            if records[index] = '\000' then
                let path = records.Substring(start, index - start)
                match path with
                | "goals/0007a-canonical-ir-chat-translation.md" | "docs/design.md" | ".harness/evidence-frozen.txt" -> ()
                // Git emits canonical repo-relative paths; the trailing slash bounds the evidence segment.
                | _ when path.StartsWith("docs/evidence/", StringComparison.Ordinal) && path.Length > "docs/evidence/".Length -> ()
                | _ -> invalid "non-evidence path since the CI code commit: %A" path
                start <- index + 1
        if start <> records.Length then invalid "unterminated NUL-delimited git path record"

    let private requireEvidenceOnlyCommits root commit =
        requireCodeAncestor root commit
        // Disable rename detection so git reports both the forbidden old path and the new path.
        let result = Proc.runCaptureIn root "git" [ "diff"; "--name-only"; "-z"; "--no-renames"; commit; "HEAD"; "--" ]
        if result.ExitCode <> 0 || result.Truncated then invalid "could not read complete git diff paths since %s" commit
        checkPaths result.Stdout

    let private verifyPaths action =
        try
            action ()
            Ok ()
        with
        | :? InvalidDataException as error -> Error error.Message

    let pathProof () =
        let allowed = "docs/evidence/file\nwith a newline.json\000goals/0007a-canonical-ir-chat-translation.md\000docs/design.md\000.harness/evidence-frozen.txt\000"
        let outside = "src/forbidden.cs\000"
        let passed =
            verifyPaths (fun () -> checkPaths allowed) = Ok ()
            && verifyPaths (fun () -> checkPaths (allowed + outside)) =
                Error(sprintf "non-evidence path since the CI code commit: %A" "src/forbidden.cs")
        "evidence-clauses.path-outside", passed, "permitted evidence paths with embedded newline pass; the additional src/ path fails"

    let private writeJson path value =
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonSerializerOptions(WriteIndented = true)) + "\n")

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
                requireCodeAncestor root commit

                if git root [ "merge-base"; "--is-ancestor"; "HEAD"; commit ] <> 0 then
                    invalid "test checkout does not match CI code commit %s" commit

                writeJson (Path.Combine(directory, originFile)) {| commit = commit; runId = runId; runAttempt = attempt |}
            elif result.ExitCode = 0 then
                invalid "successful CI test run did not publish TRX: %s" directory

        result

    let private jsonString (row: JsonElement) (key: string) =
        match row.TryGetProperty key with
        | false, _ -> None
        | true, value when value.ValueKind = JsonValueKind.String && not (String.IsNullOrWhiteSpace(value.GetString())) ->
            Some(value.GetString())
        | _ -> invalid "%s must be a non-empty JSON string" key

    let verify root =
        try
            let path = Path.Combine(CaseResults.evidenceDirectory root, "clauses.check.json")
            use stream = File.OpenRead path
            use doc = JsonDocument.Parse stream
            let commit = jsonString doc.RootElement "commit" |> Option.defaultWith (fun () -> invalid "%s has no commit" path)
            requireEvidenceOnlyCommits root commit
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

    let private xmlAttribute (element: XElement) name =
        let attribute = element.Attribute(XName.Get name)

        if isNull attribute || String.IsNullOrWhiteSpace attribute.Value then
            invalid "TRX %s has no %s attribute" element.Name.LocalName name

        attribute.Value

    let private xmlChild (element: XElement) name =
        let child = element.Element(trxNs + name)
        if isNull child then invalid "TRX %s has no %s element" element.Name.LocalName name
        child

    let private readTrx (path: string) (add: string -> string -> unit) =
        let root = TrxCounters.readTestRun path
        let definitions = Dictionary<string, string>(StringComparer.Ordinal)

        for definition in (xmlChild root "TestDefinitions").Elements(trxNs + "UnitTest") do
            let method = xmlChild definition "TestMethod"
            let fqn = xmlAttribute method "className" + "." + xmlAttribute method "name"

            if not (definitions.TryAdd(xmlAttribute definition "id", fqn)) then
                invalid "%s has duplicate UnitTest ids" path

        let results = (xmlChild root "Results").Elements(trxNs + "UnitTestResult")
        let mutable executed = false

        for result in results do
            let id = xmlAttribute result "testId"

            match definitions.TryGetValue id with
            | true, fqn ->
                executed <- true
                add fqn (xmlAttribute result "outcome")
            | _ -> invalid "%s has a result without a matching UnitTest definition: %s" path id

        if not executed then invalid "%s has no UnitTestResults" path

    let private readOrigin (trxPath: string) =
        let path = Path.Combine(Path.GetDirectoryName trxPath, originFile)
        use stream = File.OpenRead path
        use doc = JsonDocument.Parse stream
        let row = doc.RootElement
        let commit = jsonString row "commit" |> Option.defaultWith (fun () -> invalid "%s has no commit" path)
        let runId = row.GetProperty("runId").GetInt64()
        let attempt = row.GetProperty("runAttempt").GetInt64()
        if not (sha40 commit) || runId <= 0L || attempt <= 0L then invalid "%s has invalid CI provenance" path
        commit, runId, attempt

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

            let commit, runId, attempt = readOrigin files[0]
            requireEvidenceOnlyCommits root commit

            let selfTests = Directory.GetFiles(trxDirectory, "selftest.json", SearchOption.AllDirectories)
            if selfTests.Length = 0 then invalid "no selftest.json from CI run %d in %s" runId trxDirectory
            for path in selfTests do
                CaseResults.verifySelfTests root path

            for path in files do
                if readOrigin path <> (commit, runId, attempt) then
                    invalid "%s belongs to a different CI commit, run or attempt" path

                readTrx path add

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
