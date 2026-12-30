namespace Ghcp.Harness

module SelfTestCli =

    open System
    open System.IO
    open System.Text.Json

    let caseName = "cli.zero-match-filter"

    let private withTree (action: string -> 'a) : 'a =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-cli-").FullName

        try
            action directory
        finally
            Directory.Delete(directory, recursive = true)

    let private zeroMatch (root: string) : bool * string =
        withTree (fun temp ->
            // The self-test invocation stays a real child process: it is the end-to-end proof that a
            // harness script run reaches the CLI, the zero-match policy and the caller's exit code.
            // The other three commands run in this process, which already compiled the harness.
            let run args =
                let config = DotNet.activeRestoreConfigFile () |> Option.toList |> List.collect (fun path -> [ "--configfile"; path ])
                Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes 10.0)) "dotnet" (("fsi" :: "build.fsx" :: args) @ config)

            let invoke (args: string list) : int * string * string =
                ConsoleCapture.run (fun () -> CliDispatch.runInProcess root args)

            let unmatched expected (result: ProcCapture) =
                result.ExitCode = 1 && result.Stdout = expected + Environment.NewLine

            let unmatchedInProcess expected (code: int, output: string, _: string) =
                code = 1 && output = expected + Environment.NewLine

            let casesPath = Path.Combine(temp, "cases.json")
            let self = run [ "self-test"; "--filter"; "no-such-case"; "--json"; casesPath ]
            let selfPassed =
                unmatched "0 cases matched filter 'no-such-case'" self
                && File.Exists casesPath
                && (use stream = File.OpenRead casesPath
                    use document = JsonDocument.Parse stream
                    document.RootElement.GetProperty("cases").GetArrayLength() = 0)

            let jit = invoke [ "test"; "--filter"; "/*/*/NoSuchClassZz/*" ]
            let jitPassed = unmatchedInProcess "0 cases matched filter '/*/*/NoSuchClassZz/*'" jit

            // A report from a previous invocation cannot count as a match. Only this case's file is removed.
            let legacyResults = Directory.CreateDirectory(Path.Combine(root, "BenchmarkDotNet.Artifacts", "results"))
            let staleReport = Path.Combine(legacyResults.FullName, Guid.NewGuid().ToString("N") + "-report-full-compressed.json")
            let bench, stalePreserved =
                File.WriteAllText(staleReport, "{\"Benchmarks\":[{\"Method\":\"ParseWholePayload\"}]}")

                try
                    let result = invoke [ "bench"; "micro"; "--filter"; "NoSuchBenchZz"; "--job"; "dry" ]
                    result, File.Exists staleReport
                finally
                    File.Delete staleReport

            let benchPassed = unmatchedInProcess "0 cases matched filter 'NoSuchBenchZz'" bench && stalePreserved
            let aot = invoke [ "test"; "--aot"; "--filter"; "X" ]
            let aotPassed =
                (let code, _, error = aot in code = 2 && error = "error: test --aot does not support --filter" + Environment.NewLine)

            let detail =
                [ "self-test", self.ExitCode, selfPassed
                  "test", (let code, _, _ = jit in code), jitPassed
                  "bench micro", (let code, _, _ = bench in code), benchPassed
                  "test --aot", (let code, _, _ = aot in code), aotPassed ]
                |> List.map (fun (name, code, passed) -> sprintf "%s: exit=%d, diagnostic and evidence=%b" name code passed)
                |> String.concat "; "

            selfPassed && jitPassed && benchPassed && aotPassed, detail)

    let private isolatedFilters (root: string) : bool * string =
        withTree (fun temp ->
            // The tree stays empty: no guard fixtures, no SDK project, no harness sources. Every
            // command below is served by the process that already loaded the harness, so a command
            // that evaluated anything outside its selection fails here instead of passing silently.
            let invoke (args: string list) : int * string * string =
                ConsoleCapture.run (fun () -> CliDispatch.runInProcess temp args)

            let blank = " \t "

            let invocations =
                [ [ "self-test"; "--filter"; blank; "--json"; "cases.json" ]
                  [ "test"; "--filter"; blank ]
                  [ "bench"; "micro"; "--filter"; blank; "--job"; "dry" ] ]

            use usage = new StringWriter()
            CliUsage.usage usage
            let expected = "error: --filter must be nonblank" + Environment.NewLine + usage.ToString()

            let errors =
                [ for args in invocations do
                      let code, output, error = invoke args
                      if code <> 2 || output <> "" || error <> expected then
                          yield sprintf "%s: exit=%d, diagnostic matched=%b" args.Head code (error = expected) ]

            let wroteArtifacts =
                Directory.Exists(Path.Combine(temp, "artifacts")) || File.Exists(Path.Combine(temp, "cases.json"))

            // This tree has no guard fixtures or product projects. Unselected checks must not touch them.
            let missingCode, missingOutput, missingError = invoke [ "self-test"; "--filter"; "no-such-case"; "--json"; "missing.json" ]
            let selectedCode, _, selectedError = invoke [ "self-test"; "--filter"; "dotnet.telemetry-environment"; "--json"; "selected.json" ]
            let ruleCode, ruleOutput, ruleError = invoke [ "self-test"; "--json"; "--filter"; "scan.sdk-mismatch" ]
            let blankPathCode, blankPathOutput, _ = invoke [ "self-test"; "--json"; "" ]

            let selectedCases (json: string) =
                use document = JsonDocument.Parse json
                [ for item in document.RootElement.GetProperty("cases").EnumerateArray() ->
                      item.GetProperty("name").GetString(), item.GetProperty("passed").GetBoolean(), item.GetProperty("rule").GetString(),
                      [ for rule in item.GetProperty("rules").EnumerateArray() -> rule.GetString() ] ]

            let written name = File.ReadAllText(Path.Combine(temp, name))
            let missing =
                missingCode = 1 && missingError = ""
                && missingOutput = "0 cases matched filter 'no-such-case'" + Environment.NewLine
                && selectedCases (written "missing.json") = []
            let selected = selectedCode = 0 && selectedError = "" && selectedCases (written "selected.json") = [ ("dotnet.telemetry-environment", true, "", []) ]
            let ruleBearing = ruleCode = 0 && ruleError = "" && selectedCases ruleOutput = [ ("scan.sdk-mismatch", true, "SCAN.sdk-mismatch", [ "SCAN.sdk-mismatch" ]) ]
            let passed =
                errors.IsEmpty && not wroteArtifacts && missing && selected && ruleBearing
                && blankPathCode = 2 && blankPathOutput = ""
            passed,
            (if passed then
                 "blank filters were rejected; selected self-tests preserved rule metadata without evaluating unrelated fixtures"
             else
                 sprintf
                     "blank filters rejected=%b, no artifacts=%b, selection=%b, rule metadata=%b, blank --json path=%b, error(s)=[%s]"
                     errors.IsEmpty (not wroteArtifacts) (missing && selected) ruleBearing (blankPathCode = 2 && blankPathOutput = "")
                     (String.concat "; " errors)))

    let private suiteExitEight (root: string) : bool * string =
        withTree (fun temp ->
            let filter = Some "/*/*/NoSuchClassZz/*"
            let result =
                (DotNet.test root "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj" filter (Path.Combine(temp, "egress")) (Path.Combine(temp, "captures")))
                    .Result
            let filtered = FilterOutcome.suite filter result
            let unfiltered = FilterOutcome.suite None result
            result.ExitCode = 8 && filtered = FilterOutcome.SuiteUnmatched && unfiltered = FilterOutcome.SuiteFailed,
            sprintf "MTP exit=%d; filtered=%A; unfiltered=%A" result.ExitCode filtered unfiltered)

    let private parity (root: string) (oldJson: string) (newJson: string) (reconcileJson: string option) (verify: int -> JsonElement -> bool) : bool * string =
        withTree (fun temp ->
            let write name (text: string) =
                let path = Path.Combine(temp, name)
                File.WriteAllText(path, text)
                path

            write "Source.cs" "// old rule matched only this comment\nclass Source { } // mixed code and comment\n"
            |> ignore

            let oldPath = write "old.json" oldJson
            let newPath = write "new.json" newJson
            let reconciliations = reconcileJson |> Option.map (write "reconcile.json")
            let report = Path.Combine(temp, "parity.json")
            use diagnostic = new StringWriter()
            let code = ScanParity.run TextWriter.Null diagnostic root oldPath newPath reconciliations (Some temp) (Some report)

            if File.Exists report then
                use stream = File.OpenRead report
                use document = JsonDocument.Parse stream
                verify code document.RootElement, sprintf "exit=%d; %s" code (document.RootElement.GetRawText())
            else
                false, sprintf "exit=%d; %O" code diagnostic)

    let private reconciledCase (root: string) : bool * string =
        parity root
            """{"findings":[{"rule":"C","path":"Source.cs","line":1},{"rule":"C","path":"Source.cs","line":1},{"rule":"M","path":"Source.cs","line":3},{"rule":"E","path":"Source.cs","line":4}]}"""
            """{"findings":[{"rule":"C","path":"Source.cs","line":1},{"rule":"E","path":"Source.cs","line":4},{"rule":"M","path":"Source.cs","line":6}]}"""
            (Some """{"schema":1,"reconciliations":[{"rule":"M","path":"Source.cs","line":3,"newLine":6},{"rule":"C","path":"Source.cs","line":1,"reason":"inside a comment"}]}""")
            (fun exit result ->
                let accepted = result.GetProperty "reconciliations"
                exit = 0 && accepted.GetArrayLength() = 2
                && accepted.[0].GetProperty("newLine").GetInt32() = 6
                && accepted.[1].GetProperty("reason").GetString() = "inside a comment"
                && result.GetProperty("missing").GetArrayLength() = 0)

    let private missingCase (root: string) : bool * string =
        parity root
            """{"findings":[{"rule":"M","path":"Source.cs","line":3},{"rule":"M","path":"Source.cs","line":3}]}"""
            """{"findings":[{"rule":"M","path":"Source.cs","line":3}]}"""
            None
            (fun exit result ->
                let remaining = result.GetProperty "missing"
                exit = 1 && remaining.GetArrayLength() = 1 && remaining.[0].GetProperty("line").GetInt32() = 3)

    let private invalidCase (root: string) : bool * string =
        parity root
            """{"findings":[{"rule":"C","path":"Source.cs","line":2},{"rule":"M","path":"Source.cs","line":3},{"rule":"M","path":"Source.cs","line":4}]}"""
            """{"findings":[{"rule":"M","path":"Source.cs","line":6}]}"""
            (Some """{"schema":1,"reconciliations":[{"rule":"C","path":"Source.cs","line":2,"reason":"inside a comment"},{"rule":"M","path":"Source.cs","line":3,"newLine":6},{"rule":"M","path":"Source.cs","line":4,"newLine":6}]}""")
            (fun exit result ->
                let remaining = result.GetProperty "missing"
                exit = 1 && result.GetProperty("reconciliations").GetArrayLength() = 1
                && [ for item in remaining.EnumerateArray() -> item.GetProperty("line").GetInt32() ] = [ 2; 4 ]
                && result.GetProperty("errors").GetArrayLength() = 2)

    let private crossFileMoveCase (root: string) : bool * string =
        let moved = """{"rule":"M","path":"Source.cs","line":3,"newPath":"Destination.cs","newLine":3}"""
        let oldJson = """{"findings":[{"rule":"M","path":"Source.cs","line":3}]}"""
        let newJson = """{"findings":[{"rule":"M","path":"Destination.cs","line":3}]}"""
        let reconcile entries = Some(sprintf """{"schema":1,"reconciliations":[%s]}""" entries)

        let accepted, acceptedDetail =
            parity root oldJson newJson (reconcile moved) (fun exit result ->
                let entries = result.GetProperty "reconciliations"
                exit = 0 && entries.GetArrayLength() = 1
                && entries.[0].GetProperty("newPath").GetString() = "Destination.cs"
                && entries.[0].GetProperty("newLine").GetInt32() = 3)

        let rejected, rejectedDetail =
            let oldJson = """{"findings":[
                {"rule":"M","path":"Source.cs","line":3},
                {"rule":"M","path":"Second.cs","line":4},
                {"rule":"X","path":"Second.cs","line":4}]}"""
            let newJson = """{"findings":[
                {"rule":"M","path":"Destination.cs","line":3},
                {"rule":"M","path":"Second.cs","line":3},
                {"rule":"Y","path":"Destination.cs","line":3},
                {"rule":"X","path":"Elsewhere.cs","line":3}]}"""
            let entries = moved + """,
                {"rule":"M","path":"Second.cs","line":4,"newPath":"Destination.cs","newLine":3},
                {"rule":"X","path":"Second.cs","line":4,"newPath":"Destination.cs","newLine":3}"""

            parity root
                oldJson newJson (reconcile entries)
                (fun exit result ->
                    let remaining = result.GetProperty "missing"
                    exit = 1 && result.GetProperty("reconciliations").GetArrayLength() = 1
                    && [ for item in remaining.EnumerateArray() -> item.GetProperty("rule").GetString() ] = [ "M"; "X" ]
                    && result.GetProperty("errors").GetArrayLength() = 2)

        accepted && rejected, sprintf "valid move: %s; reused or mismatched destination: %s" acceptedDetail rejectedDetail

    let private overlappingMovesCase root =
        parity root
            """{"findings":[{"rule":"M","path":"Source.cs","line":3},{"rule":"M","path":"Source.cs","line":5},{"rule":"F","path":"Old.csproj","line":0}]}"""
            """{"findings":[{"rule":"M","path":"Source.cs","line":5},{"rule":"M","path":"Source.cs","line":7},{"rule":"F","path":"New.csproj","line":0}]}"""
            (Some """{"schema":1,"reconciliations":[{"rule":"M","path":"Source.cs","line":3,"newLine":5},{"rule":"M","path":"Source.cs","line":5,"newLine":7},{"rule":"F","path":"Old.csproj","line":0,"newPath":"New.csproj","newLine":0}]}""")
            (fun exit result ->
                let entries = result.GetProperty "reconciliations"
                exit = 0 && result.GetProperty("missing").GetArrayLength() = 0
                && [ for entry in entries.EnumerateArray() -> entry.GetProperty("newLine").GetInt32() ] = [ 5; 7; 0 ])

    let private ruleMigrationCase root =
        let reconciliation =
            File.ReadAllText(Path.Combine(root, "docs/evidence/0002d-parser-rule-security-guards/parity-reconciliations/secret-log-guard.fail-prompt.json"))
        let oldJson = """{"findings":[{"rule":"SECRETLOG.banned-placeholder","path":"src/Ghcp/Features/RequestActivity/RequestActivityLog.cs","line":9}]}"""
        let newJson = """{"findings":[{"rule":"RS0030","path":"src/Ghcp/Features/RequestActivity/RequestActivityLog.cs","line":9}]}"""

        let accepted, acceptedDetail =
            parity root oldJson newJson (Some reconciliation) (fun exit result ->
                let entries = result.GetProperty "reconciliations"
                exit = 0 && entries.GetArrayLength() = 1
                && entries.[0].GetProperty("newRule").GetString() = "RS0030"
                && result.GetProperty("missing").GetArrayLength() = 0)

        let required, requiredDetail =
            parity root oldJson newJson None (fun exit result ->
                exit = 1 && result.GetProperty("missing").GetArrayLength() = 1)

        accepted && required, sprintf "with approved entry: %s; without entry: %s" acceptedDetail requiredDetail

    let private unapprovedMigrationCase root =
        let path = "src/Ghcp/Features/RequestActivity/RequestActivityLog.cs"
        parity root
            (sprintf """{"findings":[{"rule":"SECRETLOG.banned-placeholder","path":"%s","line":9},{"rule":"SECRETLOG.banned-placeholder","path":"%s","line":10}]}""" path path)
            (sprintf """{"findings":[{"rule":"OTHER","path":"%s","line":9},{"rule":"RS0030","path":"%s","line":10}]}""" path path)
            (Some(sprintf """{"schema":1,"reconciliations":[{"rule":"SECRETLOG.banned-placeholder","path":"%s","line":9,"newRule":"OTHER","newLine":9},{"rule":"SECRETLOG.banned-placeholder","path":"%s","line":10,"newRule":"RS0030","newLine":10}]}""" path path))
            (fun exit result ->
                exit = 1 && result.GetProperty("reconciliations").GetArrayLength() = 0
                && result.GetProperty("missing").GetArrayLength() = 2
                && [ for problem in result.GetProperty("errors").EnumerateArray() -> problem.GetString() ] =
                    [ sprintf "SECRETLOG.banned-placeholder %s:9: unapproved rule migration to OTHER %s:9" path path
                      sprintf "SECRETLOG.banned-placeholder %s:10: unapproved rule migration to RS0030 %s:10" path path ])

    let private redundantMovesCase root =
        let rejects expected exit (result: JsonElement) =
            let errors = result.GetProperty "errors"
            exit = 1 && result.GetProperty("reconciliations").GetArrayLength() = 0
            && errors.GetArrayLength() = 1 && errors.[0].GetString() = expected

        let cycle, cycleDetail =
            parity root
                """{"findings":[{"rule":"M","path":"Source.cs","line":3},{"rule":"M","path":"Source.cs","line":5},{"rule":"M","path":"Source.cs","line":10}]}"""
                """{"findings":[{"rule":"M","path":"Source.cs","line":5},{"rule":"M","path":"Source.cs","line":10},{"rule":"M","path":"Source.cs","line":20}]}"""
                (Some """{"schema":1,"reconciliations":[{"rule":"M","path":"Source.cs","line":3,"newLine":20},{"rule":"M","path":"Source.cs","line":5,"newLine":10},{"rule":"M","path":"Source.cs","line":10,"newLine":5}]}""")
                (rejects "moved reconciliations contain a redundant cycle")

        let spare, spareDetail =
            parity root
                """{"findings":[{"rule":"M","path":"Source.cs","line":3}]}"""
                """{"findings":[{"rule":"M","path":"Source.cs","line":3},{"rule":"M","path":"Source.cs","line":5}]}"""
                (Some """{"schema":1,"reconciliations":[{"rule":"M","path":"Source.cs","line":3,"newLine":5}]}""")
                (rejects "M Source.cs:3: move is unnecessary; a spare exact new finding remains")

        cycle && spare, sprintf "cycle with a useful move: %s; spare exact match: %s" cycleDetail spareDetail

    let private commentMasksExactCase root =
        let findings = """{"findings":[{"rule":"C","path":"Source.cs","line":1}]}"""
        parity root findings findings
            (Some """{"schema":1,"reconciliations":[{"rule":"C","path":"Source.cs","line":1,"reason":"inside a comment"}]}""")
            (fun exit result ->
                let errors = result.GetProperty "errors"
                exit = 1 && result.GetProperty("reconciliations").GetArrayLength() = 0
                && result.GetProperty("missing").GetArrayLength() = 0
                && errors.GetArrayLength() = 1
                && errors.[0].GetString() = "C Source.cs:1: an exact new finding cannot be reconciled as a comment")

    let private implementations =
        [ caseName, true, zeroMatch
          "cli.blank-filter", false, isolatedFilters
          "cli.unfiltered-suite-exit-eight", true, suiteExitEight
          "scan-parity.reconciled", false, reconciledCase
          "scan-parity.missing", false, missingCase
          "scan-parity.invalid-reconciliation", false, invalidCase
          "scan-parity.cross-file-move", false, crossFileMoveCase
          "scan-parity.overlapping-and-file-level-moves", false, overlappingMovesCase
          "scan-parity.rule-migration", false, ruleMigrationCase
          "scan-parity.unapproved-rule-migration", false, unapprovedMigrationCase
          "scan-parity.redundant-moves", false, redundantMovesCase
          "scan-parity.comment-masks-exact", false, commentMasksExactCase ]

    let private splitListName = "prim.cli-split-list"

    let caseNames = splitListName :: (implementations |> List.map (fun (name, _, _) -> name))
    let productCaseNames = implementations |> List.choose (fun (name, productProcess, _) -> if productProcess then Some name else None)

    let cases root includeProductProcesses splitList =
        [ yield splitListName, lazy (
              let actual = splitList " , alpha, ,beta gamma,\tdelta ,"
              actual = [ "alpha"; "beta gamma"; "delta" ], sprintf "parsed option list: %A" actual)
          for name, productProcess, run in implementations do
              if includeProductProcesses || not productProcess then yield name, lazy (run root) ]
