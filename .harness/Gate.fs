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
          Lines: string list }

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
            Title = "Naming rules R1-R7"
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
          { Id = "evidence-guard"
            Title = "Mutation evidence guard and goal lifecycle"
            Group = "guards" }
          { Id = "deprecated-field-guard"
            Title = "Deprecated fields absent from expected-upstream fixtures"
            Group = "guards" }
          { Id = "secrets"
            Title = "gitleaks over the tracked tree"
            Group = "guards" }
          { Id = "self-test"
            Title = "Guard self-tests (fixtures, scanner, bench compare/report)"
            Group = "guards" }
          { Id = "test"
            Title = "JIT tests (CodecTests, HostTests)"
            Group = "tests" }
          { Id = "test-aot"
            Title = "NativeAOT codec tests (same count as JIT)"
            Group = "tests" }
          { Id = "test-egress"
            Title = "Test egress canary (JIT and NativeAOT)"
            Group = "tests" }
          { Id = "smoke"
            Title = "AOT smoke (publish, forwards, errors)"
            Group = "tests" }
          { Id = "deprecated-field-guard-captures"
            Title = "Deprecated fields absent from mock captures (deprecated-field-guard --captures artifacts/mock-captures)"
            Group = "tests" } ]

    let groups : string list = [ "all"; "build"; "guards"; "tests" ]

    let statusString (status: CheckStatus) : string =
        match status with
        | Pass -> "PASS"
        | Fail -> "FAIL"
        | Skip -> "SKIP"

    let selectChecks (group: string option) : Result<CheckSpec list, string> =
        match group with
        | None
        | Some "all" -> Ok checks
        | Some name ->
            let matched = checks |> List.filter (fun check -> check.Group = name)

            if matched.IsEmpty then
                Error(sprintf "unknown group: %s (expected one of: %s)" name (String.concat ", " groups))
            else
                Ok matched

    /// Guards in `guards` all return findings; a pass prints the scanned scope so it is not vacuous.
    let private runGuard (root: string) (id: string) : CheckStatus * string * string list =
        let findings = GuardRegistry.scan root id
        let scope = GuardRegistry.summary root id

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

    /// Captures mode: the mock request log the `test` and `smoke` checks leave under `artifacts/`.
    let private runCaptures (root: string) : CheckStatus * string * string list =
        let directory = MockCaptures.directory root
        let scan = DeprecatedFieldGuard.scanCaptures directory
        let missingSources = MockCaptures.missingSources root
        let coverage = MockCaptures.coverageDetail root
        let scope = sprintf "%d capture files, %d upstream requests (%s)" scan.Files scan.Requests coverage

        if not scan.Findings.IsEmpty then
            Fail,
            sprintf "%d finding(s), %s" scan.Findings.Length scope,
            scan.Findings |> List.map DeprecatedFieldGuard.format |> List.truncate 25
        elif not missingSources.IsEmpty then
            Fail,
            sprintf "captures below count threshold (%s missing >= 1 file): %s" (String.concat ", " missingSources) scope,
            [ sprintf "expected >= 1 capture file under %s and %s" (MockCaptures.testDirectory root) (MockCaptures.smokeDirectory root) ]
        else
            Pass, "0 findings, " + scope, []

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

    let private executeCheck (root: string) (rid: string) (reusePublished: bool) (spec: CheckSpec) (asJson: bool) : CheckOutcome =
        if not asJson then
            printfn ""
            printfn "== %s" spec.Title

        let watch = Stopwatch.StartNew()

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
                    let results = SelfTest.run root
                    let failed = results |> List.filter (fun result -> not result.Passed)

                    let allLines =
                        results
                        |> List.map (fun result ->
                            sprintf "%s %s: %s" (if result.Passed then "PASS" else "FAIL") result.Case result.Detail)

                    if failed.IsEmpty then
                        Pass, sprintf "%d guard cases" results.Length, allLines
                    else
                        Fail,
                        sprintf
                            "%d/%d guard case(s) failed: %s"
                            failed.Length
                            results.Length
                            (failed |> List.map (fun result -> result.Case) |> String.concat ", "),
                        allLines
                | "secrets" -> runSecrets root
                | "test" ->
                    let suites =
                        [ "codec", "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"
                          "host", "tests/Ghcp.HostTests/Ghcp.HostTests.csproj" ]

                    let results =
                        suites
                        |> List.map (fun (name, project) ->
                            let directory = Path.Combine(root, "artifacts", "test-egress", "test", name)
                            name, DotNet.test root project None directory, TestEgress.checkSuiteReport directory)

                    let failureLines =
                        results
                        |> List.collect (fun (name, result, egress) ->
                            let failingTests =
                                if result.ExitCode <> 0 then DotNet.failedTestNames result else []

                            [ for testName in failingTests do
                                  yield sprintf "%s failed test: %s" name testName
                              if result.ExitCode <> 0 then
                                  yield! Output.failLines (Output.combined result.Stdout result.Stderr)
                              match egress with
                              | Ok _ -> ()
                              | Error message -> yield message ])

                    let clean =
                        results
                        |> List.forall (fun (_, result, egress) ->
                            result.ExitCode = 0
                            && (match egress with
                                | Ok _ -> true
                                | Error _ -> false))

                    if clean then
                        let detail =
                            results
                            |> List.map (fun (name, result, egress) ->
                                sprintf "%s: %s (%s)" name (DotNet.testCounts result) (Result.defaultValue "" egress))
                            |> String.concat "; "

                        Pass, detail, []
                    else
                        let detail =
                            results
                            |> List.map (fun (name, result, egress) ->
                                let failingTests =
                                    if result.ExitCode <> 0 then DotNet.failedTestNames result else []

                                let failedSuffix =
                                    if failingTests.IsEmpty then
                                        ""
                                    else
                                        ", failed tests: " + String.concat ", " failingTests

                                sprintf
                                    "%s exit %d (%s)%s"
                                    name
                                    result.ExitCode
                                    (match egress with
                                     | Ok value -> value
                                     | Error message -> message)
                                    failedSuffix)
                            |> String.concat "; "

                        Fail, detail, failureLines
                | "test-aot" ->
                    let outcome = AotTests.run root rid

                    (if outcome.Passed then Pass else Fail), outcome.Detail, outcome.Lines
                | "test-egress" ->
                    let outcome = TestEgress.run root rid (TestEgress.isDeniedMode ())
                    (if outcome.Passed then Pass else Fail), outcome.Detail, outcome.Lines
                | "smoke" ->
                    let cases = Smoke.run root rid reusePublished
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
                | "deprecated-field-guard-captures" -> runCaptures root
                | guard when List.contains guard GuardRegistry.names -> runGuard root guard
                | other -> Fail, "unknown check: " + other, []
            with ex ->
                Fail, ex.Message, []

        watch.Stop()

        { Id = spec.Id
          Title = spec.Title
          Status = status
          Detail = detail
          Ms = watch.ElapsedMilliseconds
          Lines = lines }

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
        writer.WriteNumber("schema_version", 1)
        writer.WriteBoolean("ok", report.Ok)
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

    let runWithOptions (root: string) (rid: string) (group: string option) (asJson: bool) (reusePublished: bool) : int =
        match selectChecks group with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok selected ->
            let outcomes = selected |> List.map (fun spec -> executeCheck root rid reusePublished spec asJson)
            let report = buildReport outcomes

            if asJson then
                Console.Out.WriteLine(formatJson report)
            else
                Console.Out.WriteLine()
                writeHumanReport Console.Out report

            if report.Ok then 0 else 1
