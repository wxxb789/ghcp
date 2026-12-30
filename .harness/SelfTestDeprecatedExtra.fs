namespace Ghcp.Harness

/// Additional `deprecated-field-guard` self-test cases: outer-record integrity, redacted diagnostics,
/// proxy-log exclusion, strict per-directory fixture scope, and JSON nesting beyond the old 64-level limit.
module SelfTestDeprecatedExtra =

    open System
    open System.IO
    open System.Security.Cryptography
    open System.Text.Json

    let private fixtureRoot (root: string) (case: string) : string =
        Path.Combine(root, ".harness", "fixtures", "deprecated-field-guard", case)

    let private describe (findings: DeprecatedFieldGuard.DeprecatedFinding list) : string =
        if findings.IsEmpty then
            "0 findings"
        else
            findings |> List.map (fun finding -> finding.Rule) |> List.distinct |> String.concat ", "

    let private formatFindings (findings: DeprecatedFieldGuard.DeprecatedFinding list) : string =
        if findings.IsEmpty then
            "0 findings"
        else
            findings |> List.map DeprecatedFieldGuard.format |> String.concat "; "

    let private duplicateRecordCase (root: string) : bool * string =
        let scan =
            DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture-duplicate-record-key")

        let matched =
            scan.Files = 1
            && scan.Requests = 0
            && scan.Findings =
                [ { Rule = "DEPRECATED.capture-record"
                    Path = "requests-1.jsonl"
                    Line = 1
                    Message = "a captured request record repeats a property name" } ]

        matched, sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings)

    let private redactedDiagnosticsCase (root: string) : bool * string =
        let scan =
            DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture-secret-diagnostics")

        let formatted = scan.Findings |> List.map DeprecatedFieldGuard.format |> String.concat "; "

        let findingsMatched =
            match scan.Findings with
            | [ bodyDuplicate; bodyParse; recordDuplicate ] ->
                bodyDuplicate = { Rule = "DEPRECATED.capture-body"
                                  Path = "requests-1.jsonl"
                                  Line = 1
                                  Message =
                                    "a captured chat request body is not a valid JSON object: the JSON document repeats a property name" }
                && bodyParse = { Rule = "DEPRECATED.capture-body"
                                 Path = "requests-1.jsonl"
                                 Line = 2
                                 Message = "a captured chat request body is not JSON" }
                && recordDuplicate = { Rule = "DEPRECATED.capture-record"
                                       Path = "requests-1.jsonl"
                                       Line = 3
                                       Message = "a captured request record repeats a property name" }
            | _ -> false

        let matched =
            scan.Files = 1
            && scan.Requests = 0
            && findingsMatched
            && formatted =
                ("DEPRECATED.capture-body requests-1.jsonl:1 a captured chat request body is not a valid JSON object: the JSON document repeats a property name; "
                 + "DEPRECATED.capture-body requests-1.jsonl:2 a captured chat request body is not JSON; "
                 + "DEPRECATED.capture-record requests-1.jsonl:3 a captured request record repeats a property name")

        matched, formatted

    let private proxyLogCase (root: string) : bool * string =
        let scan = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "pass-capture-proxy-log")

        let matched =
            scan.Files = 1 && scan.Requests = 1 && scan.Findings.IsEmpty

        matched, sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings)

    let private fixtureRulesCase (root: string) : bool * string =
        let directory = fixtureRoot root "rules-scope"
        let scan = DeprecatedFieldGuard.scanWith directory (Repo.treeFiles directory)
        let matched = scan.Files = 2 && scan.Findings.IsEmpty

        matched, sprintf "%d files, %s" scan.Files (formatFindings scan.Findings)

    let private runDirectoryCase () : bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-run-" + Guid.NewGuid().ToString("N"))

        try
            let run = MockCaptures.createRun tree
            let otherRun = MockCaptures.createRun tree
            let runs = MockCaptures.runsDirectory tree
            let clean = """{"path":"/chat/completions","body":"{\"model\":\"m\",\"messages\":[]}"}""" + "\n"
            let dirty = """{"path":"/chat/completions","body":"{\"model\":\"m\",\"max_tokens\":64}"}""" + "\n"
            let staleRun = Path.Combine(runs, "stale-run")
            Directory.CreateDirectory staleRun |> ignore
            File.WriteAllText(Path.Combine(staleRun, "requests-stale.jsonl"), dirty)
            let testDirectory = MockCaptures.testDirectory run
            let hostSuite = MockCaptures.suiteDirectory run "tests/Ghcp.HostTests/Ghcp.HostTests.csproj"
            Directory.CreateDirectory hostSuite |> ignore
            File.WriteAllText(Path.Combine(hostSuite, "requests-1.jsonl"), clean)
            let smokeDirectory = MockCaptures.smokeDirectory run
            Directory.CreateDirectory smokeDirectory |> ignore
            File.WriteAllText(Path.Combine(smokeDirectory, "requests-1.jsonl"), clean)
            let verdict = DeprecatedFieldGuard.evaluateCaptureRun run

            let matched =
                run <> otherRun
                && Path.GetDirectoryName run = runs
                && testDirectory = Path.Combine(run, "test")
                && smokeDirectory = Path.Combine(run, "smoke")
                && verdict.Ok
                && verdict.Scan.Files = 2
                && verdict.Scan.Requests = 2
                && verdict.Scan.Findings.IsEmpty
                && verdict.Coverage.Ok

            (matched,
             sprintf
                 "%d files, %d requests, %s; distinct runs %b"
                 verdict.Scan.Files
                 verdict.Scan.Requests
                 (formatFindings verdict.Scan.Findings)
                 (run <> otherRun))
        finally
            if Directory.Exists tree then
                try
                    Directory.Delete(tree, recursive = true)
                with _ ->
                    ()

    let private displayPathCase () : bool * string =
        let paths =
            [ "/dir/file.jsonl", "/dir/file.jsonl"
              if Path.DirectorySeparatorChar = '\\' then
                  @"\\server\share", "//server/share"
                  @"\\server\share\dir\file.jsonl", "//server/share/dir/file.jsonl"
                  @"C:\", "C:/"
                  @"C:\dir\file.jsonl", "C:/dir/file.jsonl" ]

        let failure =
            paths
            |> List.tryPick (fun (path, expected) ->
                let actual = MockCaptures.displayPath path
                if actual = expected then None else Some(sprintf "%s displayed as %s, expected %s" path actual expected))

        match failure with
        | Some detail -> false, detail
        | None -> true, sprintf "%d capture paths rendered with forward slashes" paths.Length

    /// Git's repository-local environment (the names from `git rev-parse --local-env-vars`).
    /// Clear these overrides only for temp-tree children, not for the source's tracked-file query.
    let private clearedGitEnvironment : (string * string option) list =
        [ "GIT_ALTERNATE_OBJECT_DIRECTORIES"
          "GIT_CONFIG"
          "GIT_CONFIG_PARAMETERS"
          "GIT_CONFIG_COUNT"
          "GIT_OBJECT_DIRECTORY"
          "GIT_DIR"
          "GIT_WORK_TREE"
          "GIT_IMPLICIT_WORK_TREE"
          "GIT_GRAFT_FILE"
          "GIT_INDEX_FILE"
          "GIT_NO_REPLACE_OBJECTS"
          "GIT_REPLACE_REF_BASE"
          "GIT_PREFIX"
          "GIT_SHALLOW_FILE"
          "GIT_COMMON_DIR" ]
        |> List.map (fun name -> name, None)

    /// Copies the git-tracked worktree files the guard CLI reads plus the harness source files `build.fsx`
    /// loads (so an uncommitted new module is present), without copying local untracked config or
    /// environment files. The copy is initialized as a git worktree whose index lists exactly the copied
    /// files, so the CLI's tracked-file scan has an explicit file list.
    let copyTrackedTree (initTempGitTree: string -> (string * string option) list -> unit) (root: string) (destination: string) : unit =
        let needed (relative: string) =
            let _, directories = MockCaptures.pathParts (Path.GetDirectoryName relative)

            match directories with
            | [] -> relative = "build.fsx" || relative = "Ghcp.slnx"
            | ".harness" :: "fixtures" :: _ -> false
            | ".harness" :: _ | "bench" :: "scenarios" :: _ -> true
            | "tests" :: rest -> List.contains "Fixtures" rest
            | _ -> false

        Repo.createPrivateDirectory destination

        let harnessSourceFiles =
            let directory = Path.Combine(root, ".harness")

            if Directory.Exists directory then
                Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                |> Seq.filter (fun path ->
                    let extension = Path.GetExtension path
                    String.Equals(extension, ".fs", StringComparison.OrdinalIgnoreCase)
                    || String.Equals(extension, ".fsx", StringComparison.OrdinalIgnoreCase)
                    || String.Equals(extension, ".fsproj", StringComparison.OrdinalIgnoreCase))
                |> Seq.map (fun path -> Path.GetRelativePath(root, path) |> MockCaptures.displayPath)
            else
                Seq.empty

        for relative in Seq.append (Repo.trackedFiles root) harnessSourceFiles |> Set.ofSeq do
            if needed relative then
                let sourcePath = Path.Combine(root, relative)

                if not (File.Exists sourcePath) then
                    failwithf "tracked file is missing from the worktree: %s" relative

                let targetPath = Path.Combine(destination, relative)
                Directory.CreateDirectory(Repo.parentDirectory targetPath) |> ignore
                File.Copy(sourcePath, targetPath, true)

        initTempGitTree destination clearedGitEnvironment

    let runGuard (tree: string) (jsonPath: string) : int =
        let result =
            Proc.runCapture
                tree
                ([ ("DOTNET_CLI_TELEMETRY_OPTOUT", Some "1")
                   ("TESTINGPLATFORM_TELEMETRY_OPTOUT", Some "1") ]
                 @ clearedGitEnvironment)
                (Some(TimeSpan.FromMinutes 2.0))
                "dotnet"
                [ "fsi"; "build.fsx"; "deprecated-field-guard"; "--json"; jsonPath ]

        result.ExitCode

    /// The same `deprecated-field-guard` dispatch in this process. `Repo.gitEnvironmentFor` strips the
    /// inherited git environment for any root outside the checkout, so the guard still runs as the
    /// isolated scan the child process ran; only the harness script compilation is gone.
    let runGuardInProcess (tree: string) (jsonPath: string) : int =
        let code, _, _ = ConsoleCapture.run (fun () -> CliDispatch.runInProcess tree [ "deprecated-field-guard"; "--json"; jsonPath ])
        code

    let readGuardJson (path: string) : (int * (string * string) list) option =
        if not (File.Exists path) then
            None
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText path)
                let root = document.RootElement
                let scanned = root.GetProperty("scanned").GetInt32()

                let findings =
                    root.GetProperty("findings").EnumerateArray()
                    |> Seq.map (fun finding ->
                        finding.GetProperty("rule").GetString(), finding.GetProperty("path").GetString())
                    |> List.ofSeq

                Some(scanned, findings)
            with _ ->
                None

    let private withGitIndex (value: string) (action: unit -> 'T) : 'T =
        let previous = Environment.GetEnvironmentVariable "GIT_INDEX_FILE"

        try
            Environment.SetEnvironmentVariable("GIT_INDEX_FILE", value)
            action ()
        finally
            Environment.SetEnvironmentVariable("GIT_INDEX_FILE", previous)

    let private fingerprint (path: string) : string =
        use index = File.OpenRead path
        SHA256.HashData index |> Convert.ToHexString

    let private gitEnvIsolationCase initTempGitTree (root: string) : bool * string =
        let scratch = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-gitenv-" + Guid.NewGuid().ToString("N"))

        try
            Repo.createPrivateDirectory scratch
            // Keep a valid source index for the inherited hook environment without touching the real index.
            let seed = Path.Combine(scratch, "seed")
            copyTrackedTree initTempGitTree root seed
            let callerIndex = Path.Combine(scratch, "caller-index")
            File.Copy(Path.Combine(seed, ".git", "index"), callerIndex)
            let callerBefore = fingerprint callerIndex
            let tree = Path.Combine(scratch, "temp-tree")
            let jsonPath = Path.Combine(scratch, "guard.json")

            withGitIndex callerIndex (fun () -> copyTrackedTree initTempGitTree root tree)
            let callerUntouched = callerBefore = fingerprint callerIndex

            let decoy = Path.Combine(scratch, "decoy")
            Repo.createPrivateDirectory decoy
            File.WriteAllText(Path.Combine(decoy, "marker.txt"), "decoy\n")
            initTempGitTree decoy clearedGitEnvironment

            let decoyIndex = Path.Combine(decoy, ".git", "index")
            let decoyBefore = fingerprint decoyIndex

            let exit, parsed =
                withGitIndex decoyIndex (fun () ->
                    let exit = runGuard tree jsonPath
                    exit, readGuardJson jsonPath)

            let decoyUntouched = decoyBefore = fingerprint decoyIndex

            let cleanOk =
                match parsed with
                | Some(scanned, findings) -> exit = 0 && scanned >= 1 && findings.IsEmpty
                | None -> false

            let tempOwnIndex = File.Exists(Path.Combine(tree, ".git", "index"))

            (callerUntouched && decoyUntouched && cleanOk && tempOwnIndex,
             sprintf
                 "caller index untouched %b; decoy index untouched %b; clean %b; temp index own %b"
                 callerUntouched
                 decoyUntouched
                 cleanOk
                 tempOwnIndex)
        finally
            if Directory.Exists scratch then
                try
                    Directory.Delete(scratch, recursive = true)
                with _ ->
                    ()

    let private nestedJsonBody (depth: int) (prefix: string) : string =
        let openPart = String.replicate depth "{\"a\":"
        let closePart = String.replicate depth "}"
        "{" + prefix + "\"a\":" + openPart + "{}" + closePart + "}"

    let private deepJsonCase (deprecated: bool) () : bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-deep-" + Guid.NewGuid().ToString("N"))

        try
            let body = nestedJsonBody 70 (if deprecated then "\"max_tokens\":1," else "")

            let captures = Path.Combine(tree, "captures")
            Directory.CreateDirectory captures |> ignore
            let record = sprintf """{"path":"/chat/completions","body":%s}""" (JsonSerializer.Serialize body)
            File.WriteAllText(Path.Combine(captures, "requests-1.jsonl"), record + "\n")

            let fixturePath = "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json"
            let fixture = Path.Combine(tree, fixturePath)
            Directory.CreateDirectory(Repo.parentDirectory fixture) |> ignore
            File.WriteAllText(fixture, body)

            let captureScan = DeprecatedFieldGuard.scanCaptures captures
            let fixtureScan = DeprecatedFieldGuard.scanWith tree (Repo.treeFiles tree)

            let expected path line : DeprecatedFieldGuard.DeprecatedFinding list =
                if deprecated then
                    [ { Rule = "DEPRECATED.listed-field"
                        Path = path
                        Line = line
                        Message = "max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens" } ]
                else
                    []

            let passed =
                captureScan.Files = 1
                && captureScan.Requests = 1
                && captureScan.Findings = expected "requests-1.jsonl" 1
                && fixtureScan.Files = 1
                && fixtureScan.Findings = expected fixturePath 0

            (passed,
             sprintf
                 "capture %d files/%d requests/%s; fixture %d files/%s"
                 captureScan.Files
                 captureScan.Requests
                 (describe captureScan.Findings)
                 fixtureScan.Files
                 (describe fixtureScan.Findings))
        finally
            if Directory.Exists tree then
                try
                    Directory.Delete(tree, recursive = true)
                with _ ->
                    ()

    let private surrogateKeyCase (root: string) duplicate : bool * string =
        let captureName, fixtureName =
            if duplicate then
                "fail-capture-lone-surrogate-duplicate", "fail-fixture-lone-surrogate-duplicate"
            else
                "pass-capture-lone-surrogate", "pass-fixture-lone-surrogate"

        let captures = DeprecatedFieldGuard.scanCaptures (fixtureRoot root captureName)
        let directory = fixtureRoot root fixtureName
        let fixtures = DeprecatedFieldGuard.scanWith directory (Repo.treeFiles directory)

        let matched =
            captures.Files = 1 && fixtures.Files = 1
            && (if duplicate then
                    captures.Requests = 0
                    && captures.Findings =
                        [ { Rule = "DEPRECATED.capture-body"
                            Path = "requests-1.jsonl"
                            Line = 1
                            Message =
                                "a captured chat request body is not a valid JSON object: the JSON document repeats a property name" } ]
                    && fixtures.Findings =
                        [ { Rule = "DEPRECATED.file-invalid"
                            Path = "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json"
                            Line = 0
                            Message =
                                "expected-upstream file is not a valid JSON object: the JSON document repeats a property name" } ]
                else
                    captures.Requests = 1 && captures.Findings.IsEmpty && fixtures.Findings.IsEmpty)

        (matched,
         sprintf
             "capture %d files/%d requests/%s; fixture %d files/%s"
             captures.Files
             captures.Requests
             (describe captures.Findings)
             fixtures.Files
             (describe fixtures.Findings))

    let private surrogateFieldCase (root: string) : bool * string =
        let outerFieldScan = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture-lone-surrogate-field")

        let outerFieldMatched =
            outerFieldScan.Files = 1
            && outerFieldScan.Requests = 2
            && outerFieldScan.Findings =
                [ { Rule = "DEPRECATED.capture-record"
                    Path = "requests-1.jsonl"
                    Line = 2
                    Message = "a captured request record has a string that is not valid UTF-16" }
                  { Rule = "DEPRECATED.capture-record"
                    Path = "requests-1.jsonl"
                    Line = 3
                    Message = "a captured request record has a string that is not valid UTF-16" }
                  { Rule = "DEPRECATED.listed-field"
                    Path = "requests-1.jsonl"
                    Line = 4
                    Message =
                        "max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens" } ]

        (outerFieldMatched,
         sprintf
             "%d files, %d requests, %s"
             outerFieldScan.Files
             outerFieldScan.Requests
             (formatFindings outerFieldScan.Findings))

    let cases initTempGitTree (root: string) : (string * Lazy<bool * string>) list =
        let check suffix run = "deprecated-field-guard." + suffix, lazy (run ())

        [ check "capture-duplicate-record-key" (fun () -> duplicateRecordCase root)
          check "capture-diagnostics-redacted" (fun () -> redactedDiagnosticsCase root)
          check "capture-ignores-proxy-log" (fun () -> proxyLogCase root)
          check "fixture-rules-scoped" (fun () -> fixtureRulesCase root)
          check "captures-run-scoped" runDirectoryCase
          check "capture-display-path" displayPathCase
          check "temp-tree-git-env-isolated" (fun () -> gitEnvIsolationCase initTempGitTree root)
          check "deep-json-clean" (deepJsonCase false)
          check "deep-json-deprecated" (deepJsonCase true)
          check "lone-surrogate-key" (fun () -> surrogateKeyCase root false)
          check "duplicate-lone-surrogate-key" (fun () -> surrogateKeyCase root true)
          check "capture-lone-surrogate-field" (fun () -> surrogateFieldCase root) ]
