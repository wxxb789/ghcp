namespace Ghcp.Harness

module Gate =

    open System
    open System.Diagnostics
    open System.IO
    open System.Text
    open System.Text.Json

    type CheckStatus =
        | Pass
        | Fail
        | Skip

    type CheckSpec =
        { Id: string
          Title: string
          Group: string }

    type CheckOutcome =
        { Id: string
          Title: string
          Status: CheckStatus
          Detail: string
          Ms: int64
          Lines: string list
          Findings: GuardRegistry.GuardFinding list }

    type GateReport =
        { Ok: bool
          Partial: string list
          Checks: CheckOutcome list }

    let checks : CheckSpec list =
        [ { Id = "build"
            Title = "Build solution (Release, warnaserror)"
            Group = "build" }
          { Id = "format"
            Title = "dotnet format --verify-no-changes"
            Group = "build" }
          { Id = "harness-compile"
            Title = "Harness compiles for net10.0 without a ref-pack download"
            Group = "build" }
          { Id = "loc-guard"
            Title = "LOC cap and ratchet"
            Group = "guards" }
          { Id = "naming-guard"
            Title = "Naming rules R1-R8"
            Group = "guards" }
          { Id = "platform-guard"
            Title = "Platform boundaries (R9)"
            Group = "guards" }
          { Id = "slice-deps-guard"
            Title = "Cross-slice references allowlisted"
            Group = "guards" }
          { Id = "workflow-guard"
            Title = "CI workflows: SHA pins, permissions, telemetry, RID set, SDK pin"
            Group = "guards" }
          { Id = "filetype-guard"
            Title = "No scripts or build output tracked"
            Group = "guards" }
          { Id = "lockfile-guard"
            Title = "Lock files, feeds, no IL suppression, no TestHost in codec tests"
            Group = "guards" }
          { Id = "dependency-guard"
            Title = "No Microsoft.Identity.Client dependencies"
            Group = "guards" }
          { Id = "secret-log-guard"
            Title = "No secret words in log templates"
            Group = "guards" }
          { Id = "trust-guard"
            Title = "Upstream trust bans and allowlists"
            Group = "guards" }
          { Id = "egress-guard"
            Title = "Every TUnit test project references the egress detector"
            Group = "guards" }
          { Id = "scrape-guard"
            Title = "Parser rule and primitive allowlist"
            Group = "guards" }
          { Id = "banned-api"
            Title = "Banned API suppressions and symbols"
            Group = "guards" }
          { Id = "evidence-guard"
            Title = "Mutation evidence guard and goal lifecycle"
            Group = "guards" }
          { Id = "deprecated-field-guard"
            Title = "Deprecated fields absent from expected-upstream fixtures"
            Group = "guards" }
          { Id = "source-literal-guard"
            Title = "SDK compiler rules for protocol and wire boundaries"
            Group = "guards" }
          { Id = "corpus-guard"
            Title = "Recorded corpus manifest, prose, content classes and minimum"
            Group = "guards" }
          { Id = "secrets"
            Title = "gitleaks over the tracked tree"
            Group = "guards" }
          { Id = "cli-contract"
            Title = "CLI contract schemas match snapshots"
            Group = "guards" }
          { Id = "self-test"
            Title = "Guard self-tests (fixtures, scanner, bench compare/report)"
            Group = "guards" }
          { Id = "analyzer-memory"
            Title = "Analyzer host peak memory within budget"
            Group = "guards" }
          { Id = "smoke"
            Title = "AOT smoke (publish, forwards, errors)"
            Group = "tests" }
          { Id = "test"
            Title = "JIT tests (CodecTests, HostTests)"
            Group = "tests" }
          { Id = "test-aot"
            Title = "NativeAOT codec tests (same count as JIT)"
            Group = "tests" }
          { Id = "test-egress"
            Title = "Test egress canary (JIT and NativeAOT)"
            Group = "tests" }
          { Id = "deprecated-field-guard-captures"
            Title = "Deprecated fields absent from mock captures (this run's test and smoke sources)"
            Group = "tests" }
          { Id = "ui"
            Title = "UI build: Vite output, policy, Vitest, svelte-check, budgets, 13-file manifest"
            Group = "ui" }
          { Id = "ui-contract"
            Title = "Dashboard contract schemas and generated TypeScript match"
            Group = "ui" } ]

    let groups : string list = [ "all"; "build"; "guards"; "tests"; "ui" ]

    let statusString (status: CheckStatus) : string =
        match status with
        | Pass -> "PASS"
        | Fail -> "FAIL"
        | Skip -> "SKIP"

    let selectChecks (group: string option) (only: string list) (skip: string list) : Result<CheckSpec list, string> =
        let baseChecks =
            match group with
            | None
            | Some "all" -> Ok checks
            | Some name ->
                let matched = checks |> List.filter (fun check -> check.Group = name)

                if matched.IsEmpty then
                    Error(sprintf "unknown group: %s (expected one of: %s)" name (String.concat ", " groups))
                else
                    Ok matched

        baseChecks
        |> Result.bind (fun candidates ->
            let known = checks |> List.map _.Id |> Set.ofList
            let unknown = (only @ skip) |> List.filter (fun id -> not (known.Contains id))

            if not unknown.IsEmpty then
                Error(sprintf "unknown check: %s" (String.concat ", " unknown))
            else
                let onlySet = Set.ofList only
                let skipSet = Set.ofList skip

                let selected =
                    candidates
                    |> List.filter (fun check ->
                        (onlySet.IsEmpty || onlySet.Contains check.Id) && not (skipSet.Contains check.Id))

                if selected.IsEmpty then
                    Error "no checks selected"
                else
                    Ok selected)

    /// Guards in `guards` all return findings; a pass prints the scanned scope so it is not vacuous.
    let private runGuard scope (findings: GuardRegistry.GuardFinding list) =
        if findings.IsEmpty then
            Pass, (if scope = "" then "0 findings" else "0 findings, " + scope), []
        else
            Fail,
            sprintf "%d finding(s)" findings.Length,
            findings |> List.map GuardRegistry.format |> List.truncate 25

    let private runSecrets (root: string) : CheckStatus * string * string list =
        let outcome = Secrets.run root

        if not outcome.Available then
            if HarnessCompile.isCi () then
                Fail, "gitleaks is not installed and CI=true requires it", outcome.Lines |> List.truncate 25
            else
                Skip, "gitleaks is not installed; install it or run in CI", []
        elif outcome.ExitCode = 0 then
            Pass, "no leaks", []
        else
            Fail, sprintf "gitleaks exited %d" outcome.ExitCode, outcome.Lines |> List.truncate 25

    /// Captures mode: the one shared run verdict builds this run's `test` and `smoke` sources, scans
    /// only them (never stale files from earlier runs) and applies the coverage threshold.
    let private captureOutcome captureRun (verdict: DeprecatedFieldGuard.CaptureRunVerdict) : CheckStatus * string * string list =
        let scope = verdict.Coverage.Scope

        if verdict.Ok then
            Pass, "0 findings, " + scope, []
        elif not verdict.Scan.Findings.IsEmpty then
            Fail,
            sprintf "%d finding(s), %s" verdict.Scan.Findings.Length scope,
            verdict.Scan.Findings |> List.map DeprecatedFieldGuard.format |> List.truncate 25
        else
            Fail,
            sprintf
                "captures below count threshold (%s missing >= 1 file and >= 1 upstream request): %s"
                (String.concat ", " verdict.Coverage.Missing)
                scope,
            [ sprintf
                  "expected >= 1 capture file with >= 1 generative upstream request under %s and %s"
                  (MockCaptures.testDirectory captureRun)
                  (MockCaptures.smokeDirectory captureRun) ]

    let private runHarnessCompile (root: string) : CheckStatus * string * string list =
        match HarnessCompile.run root with
        | HarnessCompile.Compiled detail -> Pass, detail, []
        | HarnessCompile.Failed(detail, lines) -> Fail, detail, lines |> List.truncate 25

    let private runFormat (root: string) : CheckStatus * string * string list =
        let result = DotNet.format root

        if result.ExitCode = 0 then
            Pass, "no formatting changes", []
        else
            Fail, sprintf "dotnet format exited %d" result.ExitCode, Output.failLines (Output.combined result.Stdout result.Stderr)

    let private runUi (root: string) : CheckStatus * string * string list =
        let stdout, stderr = Console.Out, Console.Error
        use output = new StringWriter()
        // Gate checks run serially; capture the command output without polluting --json.
        let exitCode =
            try
                Console.SetOut output
                Console.SetError output
                Ui.run root true
            finally
                Console.SetOut stdout
                Console.SetError stderr

        if exitCode = 0 then
            Pass, "artifact-free validation of the exact 4 dist files, budgets and 13-file manifest in temp", []
        else
            Fail, sprintf "ui --check exited %d" exitCode, Output.failLines (output.ToString())

    let private executeCheck (root: string) (rid: string) (reusePublished: bool) (captureRun: Lazy<string>) (batch: Lazy<Map<string, HostFinding list>>) (spec: CheckSpec) (asJson: bool) runSelfTests priorScrapeScan : CheckOutcome =
        if not asJson then
            printfn ""
            printfn "== %s" spec.Title

        let watch = Stopwatch.StartNew()
        let mutable findings = []

        let status, detail, lines =
            try
                match spec.Id with
                | "build" ->
                    let result = DotNet.build root "Release"

                    if result.ExitCode = 0 then
                        Pass, "Release, warnaserror, locked restore", []
                    else
                        Fail,
                        sprintf "dotnet build exited %d" result.ExitCode,
                        Output.failLines (Output.combined result.Stdout result.Stderr)
                | "format" -> runFormat root
                | "harness-compile" -> runHarnessCompile root
                | "self-test" ->
                    let results: SelfTest.SelfTestResult list = runSelfTests priorScrapeScan
                    let path = CaseResults.selfTestPath root
                    GuardRegistry.writeJson root (Some path) (SelfTest.formatJson results)
                    EvidenceClauses.recordSelfTestOrigin root path
                    let failed = results |> List.filter (fun result -> not result.Passed && not result.NotRun)
                    let passed = results |> List.filter (fun result -> result.Passed) |> List.length

                    let allLines =
                        results
                        |> List.map (fun result ->
                            sprintf "%s %s (%s)" (SelfTest.status result) result.Case result.Detail)

                    if failed.IsEmpty then
                        Pass, sprintf "%d guard cases passed, %d not run" passed (results.Length - passed), allLines
                    else
                        Fail,
                        sprintf
                            "%d/%d guard case(s) failed: %s"
                            failed.Length
                            results.Length
                            (failed |> List.map (fun result -> result.Case) |> String.concat ", "),
                        allLines
                | "secrets" -> runSecrets root
                | "ui" -> runUi root
                | "ui-contract" ->
                    let result = UiContract.execute root true None None
                    let lines =
                        [ if not (String.IsNullOrWhiteSpace result.Stdout) then yield result.Stdout
                          if not (String.IsNullOrWhiteSpace result.Stderr) then yield result.Stderr ]
                    if result.ExitCode = 0 then
                        Pass, "dashboard schema files and generated TypeScript match", []
                    else
                        Fail, sprintf "ui-contract --check exited %d" result.ExitCode, lines
                | "cli-contract" ->
                    let result = CliContract.execute root true None
                    let lines =
                        [ if not (String.IsNullOrWhiteSpace result.Stdout) then yield result.Stdout
                          if not (String.IsNullOrWhiteSpace result.Stderr) then yield result.Stderr ]
                    if result.ExitCode = 0 then
                        Pass, "2 CLI schema files match", []
                    else
                        Fail, sprintf "cli-contract --check exited %d" result.ExitCode, lines
                | "test" ->
                    let suites =
                        [ "codec", "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"
                          "host", "tests/Ghcp.HostTests/Ghcp.HostTests.csproj" ]

                    let results =
                        suites
                        |> List.map (fun (name, project) ->
                            let directory = Path.Combine(root, "artifacts", "test-egress", "test", name)
                            let captureDirectory = MockCaptures.suiteDirectory captureRun.Value project
                            let run = DotNet.test root project None directory captureDirectory
                            name,
                            run.Result,
                            TestEgress.checkSuiteReport directory,
                            TestTrx.read (EvidenceClauses.reportFile root directory),
                            run.ReusedBuild)

                    let failureLines =
                        results
                        |> List.collect (fun (name, result, egress, trx, _) ->
                            let failingTests =
                                match trx with
                                | Ok summary -> TestTrx.failedNames summary
                                | Error _ -> []

                            [ for testName in failingTests do
                                  yield sprintf "%s failed test: %s" name testName
                              match trx with
                              | Ok _ -> ()
                              | Error message -> yield sprintf "%s TRX: %s" name message
                              if result.ExitCode <> 0 then
                                  yield! Output.failLines (Output.combined result.Stdout result.Stderr)
                              match egress with
                              | Ok _ -> ()
                              | Error message -> yield message ])

                    let clean =
                        results
                        |> List.forall (fun (_, result, egress, trx, _) ->
                            result.ExitCode = 0
                            && (match trx with
                                | Ok summary -> summary.Failed = 0
                                | Error _ -> false)
                            && (match egress with
                                | Ok _ -> true
                                | Error _ -> false))

                    if clean then
                        let detail =
                            results
                            |> List.map (fun (name, _, egress, trx, reused) ->
                                let counts =
                                    match trx with
                                    | Ok summary -> sprintf "%d tests, %d failed" summary.Total summary.Failed
                                    | Error message -> message

                                let build = if reused then "; build reused" else ""

                                sprintf "%s: %s (%s%s)" name counts (Result.defaultValue "" egress) build)
                            |> String.concat "; "

                        Pass, detail, []
                    else
                        let detail =
                            results
                            |> List.map (fun (name, result, egress, trx, reused) ->
                                let failingTests =
                                    match trx with
                                    | Ok summary -> TestTrx.failedNames summary
                                    | Error _ -> []

                                let failedSuffix =
                                    if failingTests.IsEmpty then
                                        ""
                                    else
                                        ", failed tests: " + String.concat ", " failingTests

                                let trxDetail =
                                    match trx with
                                    | Ok summary -> sprintf "TRX %d tests, %d failed" summary.Total summary.Failed
                                    | Error message -> "TRX: " + message

                                sprintf
                                    "%s exit %d (%s; %s)%s%s"
                                    name
                                    result.ExitCode
                                    (match egress with
                                     | Ok value -> value
                                     | Error message -> message)
                                    trxDetail
                                    failedSuffix
                                    (if reused then "; build reused" else ""))
                            |> String.concat "; "

                        Fail, detail, failureLines
                | "test-aot" ->
                    let outcome = AotTests.run root rid captureRun.Value

                    (if outcome.Passed then Pass else Fail), outcome.Detail, outcome.Lines
                | "test-egress" ->
                    let outcome = TestEgress.run root rid (TestEgress.isDeniedMode ())
                    (if outcome.Passed then Pass else Fail), outcome.Detail, outcome.Lines
                | "smoke" ->
                    let cases = Smoke.run root rid reusePublished (MockCaptures.smokeDirectory captureRun.Value) (Publish.uiEmbedded root)
                    GuardRegistry.writeJson root (Some(CaseResults.smokePath root)) (SmokeSupport.formatJson cases)
                    let failed = cases |> List.filter (fun case -> not case.Passed)

                    let allLines =
                        cases
                        |> List.map (fun case ->
                            sprintf "%s %s (%s)" (if case.Passed then "PASS" else "FAIL") case.Name case.Detail)

                    if failed.IsEmpty then
                        Pass, sprintf "%d smoke checks" cases.Length, allLines
                    else
                        Fail,
                        sprintf
                            "%d/%d smoke check(s) failed: %s"
                            failed.Length
                            cases.Length
                            (SmokeSupport.failedCaseDetail cases),
                        allLines
                | "deprecated-field-guard-captures" ->
                    let verdict = DeprecatedFieldGuard.evaluateCaptureRun captureRun.Value
                    findings <- GuardRegistry.deprecatedFindings verdict.Scan.Findings
                    captureOutcome captureRun.Value verdict
                | "analyzer-memory" ->
                    // The guards and self-test above already ran every analyzer request this
                    // invocation makes; measure that child instead of scanning a second time.
                    let servers = AnalyzerHost.memoryReport ()
                    let value = AnalyzerHostMemory.verdict servers
                    let lines = AnalyzerHostMemory.describeServers servers

                    if servers.IsEmpty then
                        Skip, "no analyzer server request in this run", []
                    elif value.Ok then
                        Pass, AnalyzerHostMemory.describe value, lines
                    else
                        Fail, AnalyzerHostMemory.describe value, lines
                | guard when List.contains guard GuardRegistry.names ->
                    let grouped = if List.contains guard AnalyzerHost.batchGuards then batch.Value else Map.empty
                    let results, scope = GuardRegistry.evaluateBatch grouped root guard
                    findings <- results
                    runGuard scope findings
                | "corpus-guard" ->
                    let report = CorpusGuard.inspect root

                    findings <-
                        report.Findings
                        |> List.map (fun item ->
                            { GuardRegistry.Rule = item.Rule
                              Path = item.Path
                              Line = 0
                              Message = item.Pointer + " " + item.Message })

                    runGuard (CorpusGuard.summary report) findings
                | other -> Fail, "unknown check: " + other, []
            with ex ->
                Fail, ex.Message, []

        watch.Stop()

        { Id = spec.Id
          Title = spec.Title
          Status = status
          Detail = detail
          Ms = watch.ElapsedMilliseconds
          Lines = lines
          Findings = findings }

    let buildReport (outcomes: CheckOutcome list) : GateReport =
        let partial =
            outcomes
            |> List.choose (fun outcome ->
                match outcome.Status with
                | Skip -> Some outcome.Id
                | _ -> None)

        { Ok = not outcomes.IsEmpty && outcomes |> List.forall (fun outcome -> outcome.Status <> Fail)
          Partial = partial
          Checks = outcomes }

    let formatJson (report: GateReport) : string =
        use stream = new MemoryStream()
        use writer = new Utf8JsonWriter(stream)
        writer.WriteStartObject()
        writer.WriteNumber("schema", 1)
        writer.WriteNumber("schema_version", 1)
        writer.WriteBoolean("ok", report.Ok)
        GuardRegistry.writeFindings writer (report.Checks |> Seq.collect (fun check -> check.Findings))
        match AnalyzerHost.memoryReport () with
        | [] -> ()
        | servers -> AnalyzerHostMemory.writeJson writer servers
        writer.WriteStartArray("partial")

        for item in report.Partial do
            writer.WriteStringValue item

        writer.WriteEndArray()
        writer.WriteStartArray("checks")

        for item in report.Checks do
            writer.WriteStartObject()
            writer.WriteString("id", item.Id)
            writer.WriteString("status", statusString item.Status)
            writer.WriteString("detail", item.Detail)
            writer.WriteNumber("ms", item.Ms)
            GuardRegistry.writeFindings writer item.Findings
            writer.WriteStartArray("lines")

            for line in item.Lines do
                writer.WriteStringValue line

            writer.WriteEndArray()
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        Encoding.UTF8.GetString(stream.ToArray())

    let formatListJson () : string =
        use stream = new MemoryStream()
        use writer = new Utf8JsonWriter(stream)
        writer.WriteStartObject()
        writer.WriteNumber("schema_version", 1)
        writer.WriteStartArray("groups")

        for group in groups do
            writer.WriteStringValue group

        writer.WriteEndArray()
        writer.WriteStartArray("checks")

        for spec in checks do
            writer.WriteStartObject()
            writer.WriteString("id", spec.Id)
            writer.WriteString("title", spec.Title)
            writer.WriteString("group", spec.Group)
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        Encoding.UTF8.GetString(stream.ToArray())

    let writeList (writer: TextWriter) (asJson: bool) : unit =
        if asJson then
            writer.WriteLine(formatListJson ())
        else
            writer.WriteLine("Groups: " + String.concat ", " groups)

            for spec in checks do
                writer.WriteLine(sprintf "  %-16s [%-6s] %s" spec.Id spec.Group spec.Title)

    let private writeHumanReport (writer: TextWriter) (report: GateReport) : unit =
        for item in report.Checks do
            writer.WriteLine(
                sprintf "%-5s %s (%s) [%.2fs]" (statusString item.Status) item.Title item.Detail (float item.Ms / 1000.0)
            )

            for line in item.Lines |> List.truncate 25 do
                writer.WriteLine("  " + line)

        writer.WriteLine()
        writer.WriteLine("Timing (slowest first):")

        for item in report.Checks |> List.sortByDescending (fun check -> check.Ms) do
            writer.WriteLine(sprintf "  %.2fs  %s" (float item.Ms / 1000.0) item.Id)

        let passed = report.Checks |> List.filter (fun check -> check.Status = Pass) |> List.length
        let failed = report.Checks |> List.filter (fun check -> check.Status = Fail) |> List.length
        let skipped = report.Checks |> List.filter (fun check -> check.Status = Skip) |> List.length
        writer.WriteLine(sprintf "%d passed, %d failed, %d skipped" passed failed skipped)
        writer.WriteLine(if report.Ok then "GATE: PASS" else "GATE: FAIL")

    let runWithOptions (root: string) (rid: string) (group: string option) (only: string list) (skip: string list) (json: string option option) (reusePublished: bool) (skipRestorePreflight: bool) (cells: (string * string) list option) runSelfTests : int =
        AnalyzerHost.setCells cells

        match selectChecks group only skip with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok selected ->
            let captureRun = lazy (MockCaptures.createRun root)
            let csharpGuards = selected |> List.map _.Id |> List.filter (fun id -> List.contains id AnalyzerHost.batchGuards)
            let batch = lazy (AnalyzerHost.scanBatch root csharpGuards)
            let outcomes =
                let restoreFindings = if skipRestorePreflight then [] else DotNet.restorePolicyFindings root
                match restoreFindings with
                | [] ->
                    let mutable priorScrapeScan = None
                    [ for spec in selected do
                          let result = executeCheck root rid reusePublished captureRun batch spec json.IsSome runSelfTests priorScrapeScan
                          if spec.Id = "scrape-guard" && result.Status = Pass then priorScrapeScan <- Some result.Findings
                          yield result ]
                | errors ->
                    let findings : GuardRegistry.GuardFinding list =
                        errors |> List.map (fun item ->
                            { Rule = item.Rule; Path = item.Path; Line = item.Line; Message = item.Message })
                    [ { Id = "lockfile-guard"
                        Title = "Restore feed preflight"
                        Status = Fail
                        Detail = sprintf "%d finding(s); checks not started" findings.Length
                        Ms = 0L
                        Lines = findings |> List.map GuardRegistry.format |> List.truncate 25
                        Findings = findings } ]
            let report = buildReport outcomes

            match json with
            | Some path -> GuardRegistry.writeJson root path (formatJson report)
            | None ->
                Console.Out.WriteLine()
                writeHumanReport Console.Out report

            if report.Ok then 0 else 1
