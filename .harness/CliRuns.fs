namespace Ghcp.Harness

module CliRuns =

    open System
    open System.IO

    let validateRid (rid: string option) : Result<string, string> =
        let host = Host.hostRuntimeIdentifier ()

        match rid with
        | None -> Ok host
        | Some value ->
            if value = host then
                Ok value
            else
                Error(sprintf "--rid %s does not match the host RID %s; NativeAOT does not cross-compile" value host)

    let reportFindings (label: string) (lines: string list) : int =
        for line in lines do
            Console.Out.WriteLine("  " + line)

        if lines.IsEmpty then
            Console.Out.WriteLine(label + ": PASS")
            0
        else
            Console.Out.WriteLine(label + ": FAIL")
            1

    let private runJitTests (root: string) (testFilter: string option) : int =
        let captureRun = MockCaptures.createRun root

        let suites =
            [ "codec", "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"
              "host", "tests/Ghcp.HostTests/Ghcp.HostTests.csproj" ]
        let egressRoot = Path.Combine(root, "artifacts", "test-egress", "cli", Guid.NewGuid().ToString("N"))

        let results =
            suites
            |> List.map (fun (name, project) ->
                let directory = Path.Combine(egressRoot, name)
                let captureDirectory = MockCaptures.suiteDirectory captureRun project
                let result = (DotNet.test root project testFilter directory captureDirectory).Result
                let trx = TestTrx.read (EvidenceClauses.reportFile root directory)
                name, directory, result, FilterOutcome.suite testFilter result, trx)

        match testFilter with
        | Some value when results |> List.forall (fun (_, _, _, outcome, _) -> outcome = FilterOutcome.SuiteUnmatched) ->
            for name, _, _, _, _ in results do
                Console.Error.WriteLine(sprintf "%s: no tests matched the filter" name)
            FilterOutcome.unmatched value
        | _ ->
            let mutable passed = true

            for name, directory, result, outcome, trx in results do
                if outcome = FilterOutcome.SuiteUnmatched then
                    Console.Out.WriteLine(sprintf "%s: no tests matched the filter" name)
                else
                    let counts =
                        match trx with
                        | Ok summary ->
                            if summary.Failed <> 0 then passed <- false
                            Ok(sprintf "%d tests, %d failed" summary.Total summary.Failed)
                        | Error message ->
                            passed <- false
                            Error message

                    match TestEgress.checkSuiteReport directory, counts with
                    | Ok detail, Ok text -> Console.Out.WriteLine(sprintf "%s: %s (%s)" name text detail)
                    | Error message, Ok text ->
                        passed <- false
                        Console.Out.WriteLine(sprintf "%s: %s; %s" name text message)
                        if outcome = FilterOutcome.SuitePassed then Console.Error.WriteLine(sprintf "%s egress: %s" name message)
                    | Ok detail, Error message ->
                        Console.Out.WriteLine(sprintf "%s: %s (%s)" name message detail)
                    | Error egress, Error message ->
                        passed <- false
                        Console.Out.WriteLine(sprintf "%s: %s; %s" name message egress)

                    if outcome = FilterOutcome.SuiteFailed then
                        passed <- false
                        match trx with
                        | Ok summary ->
                            for failedName in TestTrx.failedNames summary do
                                Console.Error.WriteLine(sprintf "%s failed test: %s" name failedName)
                        | Error _ -> ()
                        for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                            Console.Error.WriteLine(line)

            if passed then 0 else 1
    let runTests (root: string) (testFilter: string option) (aot: bool) : int =
        if not aot then
            runJitTests root testFilter
        elif testFilter.IsSome then
            Console.Error.WriteLine("error: test --aot does not support --filter")
            2
        else
            let captureRun = MockCaptures.createRun root
            let outcome = AotTests.run root (Host.hostRuntimeIdentifier ()) captureRun
            Console.Out.WriteLine(outcome.Detail)

            for line in outcome.Lines do
                Console.Error.WriteLine(line)

            if outcome.Passed then 0 else 1

    let runTestEgress (root: string) (expectDenied: bool) : int =
        let outcome = TestEgress.run root (Host.hostRuntimeIdentifier ()) (expectDenied || TestEgress.isDeniedMode ())

        for line in outcome.Lines do
            Console.Out.WriteLine(line)

        Console.Out.WriteLine(
            (if outcome.Passed then "TEST-EGRESS: PASS (" else "TEST-EGRESS: FAIL (") + outcome.Detail + ")"
        )

        if outcome.Passed then 0 else 1

    let runPublish (root: string) (rid: string option) : int =
        match validateRid rid with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok resolvedRid ->
            try
                let artifacts = Publish.publishProjects root resolvedRid Publish.allProjects

                for artifact in artifacts do
                    Console.Out.WriteLine(
                        sprintf
                            "%s: %.2f MB, %d IL warnings"
                            (Path.GetFileName artifact.Executable)
                            (Publish.megabytes artifact.Bytes)
                            artifact.IlWarnings
                    )

                let ghcp = artifacts |> List.find (fun artifact -> artifact.Project = "src/Ghcp/Ghcp.csproj")
                let versionExit = Publish.versionExitCode ghcp.Executable
                Console.Out.WriteLine(sprintf "ghcp --version: exit %d" versionExit)
                Console.Out.WriteLine(sprintf "ui embedded: %b" (Publish.uiEmbedded root))
                if versionExit = 0 then 0 else 1
            with ex ->
                Console.Error.WriteLine("publish failed: " + ex.Message)
                1

    let runSmoke (root: string) (rid: string option) (reusePublished: bool) json (requireUi: bool) : int =
        match validateRid rid with
        | Error message ->
            Console.Error.WriteLine("error: " + message)
            2
        | Ok resolvedRid ->
            try
                let captureRun = MockCaptures.createRun root
                let cases = Smoke.run root resolvedRid reusePublished (MockCaptures.smokeDirectory captureRun) requireUi

                match json with
                | Some path -> GuardRegistry.writeJson root path (SmokeSupport.formatJson cases)
                | None ->
                    for case in cases do
                        Console.Out.WriteLine(
                            sprintf "%s %s (%s)" (if case.Passed then "PASS" else "FAIL") case.Name case.Detail
                        )

                    if cases |> List.forall (fun case -> case.Passed) then
                        Console.Out.WriteLine(sprintf "SMOKE: PASS (%d checks)" cases.Length)
                    else
                        Console.Out.WriteLine("SMOKE: FAIL")

                if cases |> List.forall (fun case -> case.Passed) then 0 else 1
            with ex ->
                Console.Error.WriteLine("smoke failed: " + ex.Message)
                1

    let runFormat (root: string) : int =
        let result = DotNet.format root

        if result.ExitCode = 0 then
            Console.Out.WriteLine("FORMAT: PASS")
            0
        else
            for line in Output.failLines (Output.combined result.Stdout result.Stderr) do
                Console.Error.WriteLine(line)

            Console.Out.WriteLine("FORMAT: FAIL")
            1

    let runHarnessCompile (root: string) : int =
        match HarnessCompile.run root with
        | HarnessCompile.Compiled detail ->
            Console.Out.WriteLine("HARNESS-COMPILE: PASS (" + detail + ")")
            0
        | HarnessCompile.Failed(detail, lines) ->
            for line in lines do
                Console.Error.WriteLine(line)

            Console.Out.WriteLine("HARNESS-COMPILE: FAIL (" + detail + ")")
            1

    let runSecrets (root: string) : int =
        let outcome = Secrets.run root

        if not outcome.Available then
            if HarnessCompile.isCi () then
                Console.Error.WriteLine("SECRETS: FAIL (gitleaks is not installed and CI=true requires it)")
                1
            else
                Console.Out.WriteLine("SECRETS: SKIP (gitleaks is not installed)")
                0
        else
            for line in outcome.Lines do
                Console.Out.WriteLine("  " + line)

            if outcome.ExitCode = 0 then
                Console.Out.WriteLine("SECRETS: PASS")
                0
            else
                Console.Out.WriteLine(sprintf "SECRETS: FAIL (gitleaks exited %d)" outcome.ExitCode)
                1

    let runBenchCompare (before: string) (after: string) : int =
        try
            let outcome = BenchCompare.run before after

            for line in outcome.Lines do
                Console.Out.WriteLine(line)

            if outcome.Regression then 1 else 0
        with ex ->
            Console.Error.WriteLine("bench compare failed: " + ex.Message)
            2

    let runScanHost (root: string) (jsonPath: string option) : int =
        let findings, host = AnalyzerHost.scanHost root

        match jsonPath with
        | Some path ->
            let fullPath = if Path.IsPathRooted path then path else Path.Combine(root, path)
            Directory.CreateDirectory(Repo.parentDirectory fullPath) |> ignore

            let json =
                use stream = new MemoryStream()

                do
                    use writer = new System.Text.Json.Utf8JsonWriter(stream)
                    writer.WriteStartObject()
                    writer.WriteNumber("schema", 1)
                    writer.WriteString("rid", Host.hostRuntimeIdentifier ())
                    writer.WriteStartObject("host")
                    writer.WriteString("roslyn", host.Roslyn)
                    writer.WriteString("roslynPath", host.RoslynPath)
                    writer.WriteString("roslynCSharp", host.RoslynCSharp)
                    writer.WriteString("roslynCSharpPath", host.RoslynCSharpPath)
                    writer.WriteString("fcs", host.Fcs)
                    writer.WriteString("fcsPath", host.FcsPath)
                    writer.WriteString("sdk", host.Sdk)
                    writer.WriteString("runtimeDir", host.RuntimeDir)
                    writer.WriteEndObject()
                    writer.WriteStartArray("findings")
                    for finding in findings do
                        HostJson.writeFinding writer finding.Rule finding.Path finding.Line finding.Message

                    writer.WriteEndArray()
                    writer.WriteEndObject()

                System.Text.Encoding.UTF8.GetString(stream.ToArray())

            File.WriteAllText(fullPath, json)
        | None -> ()

        for finding in findings do
            Console.Out.WriteLine(sprintf "%s %s:%d %s" finding.Rule finding.Path finding.Line finding.Message)

        if findings.IsEmpty then
            Console.Out.WriteLine("SCAN-HOST: PASS")
            0
        else
            Console.Out.WriteLine("SCAN-HOST: FAIL")
            1

