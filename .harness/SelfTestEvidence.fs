namespace Ghcp.Harness

module SelfTestEvidence =

    open System
    open System.IO
    open EvidenceResults

    let private write (root: string) (relative: string) (content: string) =
        let path = Path.Combine(root, relative)
        Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
        File.WriteAllText(path, content)

    let private temporary action =
        let directory = Directory.CreateTempSubdirectory("ghcp-evidence-")
        let previous = Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        let previousMutation = Environment.GetEnvironmentVariable "GHCP_MUTATION_EVIDENCE_BASE"
        try
            Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", null)
            Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", null)
            action directory.FullName
        finally
            Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", previous)
            Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", previousMutation)
            for file in directory.EnumerateFiles("*", SearchOption.AllDirectories) do
                if file.IsReadOnly then file.IsReadOnly <- false
            directory.Delete(true)

    let private legacy = ".harness/evidence-legacy.json"

    let private legacyEntry (name: string, reason: string, rejected: string list) =
        let rejectedJson = rejected |> List.map (sprintf "\"%s\"") |> String.concat ","
        sprintf "{\"name\":\"%s\",\"reason\":\"%s\",\"rejected\":[%s]}" name reason rejectedJson

    let private legacyJson (entries: (string * string) list) (rejectedFor: string -> string list) =
        sprintf "{\"schema\":1,\"entries\":[%s]}\n"
            (entries
             |> List.map (fun (name, reason) -> legacyEntry (name, reason, rejectedFor name))
             |> String.concat ",")

    let private git root args =
        let result = Proc.runCapture root Repo.cleanGitEnvironment (Some(TimeSpan.FromSeconds 30.0)) "git" args
        if result.ExitCode <> 0 then failwith result.Stderr
        match Output.nonEmptyLines result.Stdout |> Array.tryHead with
        | Some line -> line
        | None -> ""

    let trackedDependencyCases (locTree: Lazy<string>) =
        let deleted = "msalruntime-deleted.dll"
        let staged =
            [ "msalruntime.dll", true
              deleted, true
              "microsoft.identity.client.nativeinterop.0.20.7.nupkg", true
              "MsalRuntimeNative.cs", false
              "msalruntime-notes.md", false ]
        let untracked = "msalruntime-untracked.dll"
        let flagged = lazy (
            let tracked = Path.Combine(locTree.Value, "dependency-tracked")
            Directory.CreateDirectory tracked |> ignore
            git tracked [ "init"; "-q"; "-b"; "main" ] |> ignore
            for filename, _ in staged do
                File.WriteAllBytes(Path.Combine(tracked, filename), [| 0uy |])
            git tracked [ "add"; "-A" ] |> ignore
            File.Delete(Path.Combine(tracked, deleted))
            File.WriteAllBytes(Path.Combine(tracked, untracked), [| 0uy |])
            GuardRegistry.scan tracked "dependency-guard"
            |> List.filter (fun finding -> finding.Rule = "DEPEND.tracked-native")
            |> List.map (fun finding -> finding.Path))
        [ for filename, expected in (untracked, false) :: staged do
              yield "dependency-guard.tracked." + filename, [], lazy (
                  let found = flagged.Value
                  List.contains filename found = expected, String.concat ", " found) ]

    let private init root =
        git root [ "init"; "-q"; "-b"; "main" ] |> ignore

    let private commit root subject =
        git root [ "add"; "-A" ] |> ignore
        git root [ "-c"; "user.name=fixture"; "-c"; "user.email=fixture@example.invalid"; "commit"; "-qm"; subject ] |> ignore
        git root [ "rev-parse"; "HEAD" ]

    let private lastScan = ResizeArray<string>()

    let private scanRules root =
        let findings = EvidenceGuard.scan root
        lastScan.Clear()
        for finding in findings do
            lastScan.Add(sprintf "%s:%d:%s:%s" finding.Path finding.Line finding.Rule finding.Message)
        findings |> List.map (fun finding -> finding.Rule) |> List.sort

    let private evidenceName name expected action =
        name, List.sort expected, lazy (
            lastScan.Clear()
            let actual = temporary action
            actual = List.sort expected,
            sprintf "expected %A; got %A; findings %s" (List.sort expected) actual (String.concat " | " lastScan))

    let private head = "## Mutation proofs\n\n"
    let private table = "| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n"
    let private sampleDoc = "docs/evidence/sample.md"
    let private path = ".harness/Fixture.fs"
    let private command = "dotnet fsi build.fsx self-test"
    let private sha = String.replicate 40 "1"
    let private source = "let one = 1\nlet two = 2\n"
    let private spec = path + ":1"

    let private harnessCaseJson name passed rule rules detail =
        let rulesJson = rules |> List.map (sprintf "\"%s\"") |> String.concat ","
        let passedText = if passed then "true" else "false"
        sprintf "{\"name\":\"%s\",\"passed\":%s,\"rule\":\"%s\",\"rules\":[%s],\"detail\":\"%s\"}" name passedText rule rulesJson detail

    let private harnessJson cases =
        sprintf "{\"schema\":1,\"cases\":[%s]}\n" (String.concat "," cases)

    let private harnessPass name = harnessJson [ harnessCaseJson name true "" [] "" ]
    let private harnessFail name = harnessJson [ harnessCaseJson name false "" [] "expected" ]
    let private harnessCase name passed = harnessJson [ harnessCaseJson name passed "" [] (if passed then "" else "expected") ]

    let private trxResult id testName outcome message =
        let output =
            if message = "" then ""
            else sprintf "<Output><ErrorInfo><Message>%s</Message></ErrorInfo></Output>" message
        sprintf "<UnitTestResult executionId=\"%s\" testId=\"%s\" testName=\"%s\" outcome=\"%s\">%s</UnitTestResult>"
            id id testName outcome output

    let private trxDefinition id className =
        sprintf "<UnitTest id=\"%s\"><Execution id=\"%s\" /><TestMethod className=\"%s\" name=\"Method\" codeBase=\"Fixture.dll\" /></UnitTest>" id id className

    let private trxWith (summaryOutcome: string option) results =
        let total = List.length results
        let passed = results |> List.filter (fun (_, _, _, outcome, _) -> outcome = "Passed") |> List.length
        let failed = results |> List.filter (fun (_, _, _, outcome, _) -> outcome = "Failed") |> List.length
        let outcome = defaultArg summaryOutcome (if failed = 0 then "Completed" else "Failed")
        let resultXml = results |> List.map (fun (id, _, testName, itemOutcome, message) -> trxResult id testName itemOutcome message) |> String.concat "\n"
        let definitionXml = results |> List.map (fun (id, className, _, _, _) -> trxDefinition id className) |> String.concat "\n"
        sprintf
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\">\n<Results>\n%s\n</Results>\n<TestDefinitions>\n%s\n</TestDefinitions>\n<ResultSummary outcome=\"%s\"><Counters total=\"%d\" executed=\"%d\" passed=\"%d\" failed=\"%d\" /></ResultSummary>\n</TestRun>\n"
            resultXml definitionXml outcome total total passed failed

    let private trx results = trxWith None results
    let private trxOne className testName outcome message =
        trx [ ("id1", className, testName, outcome, message) ]

    let private descriptorContent commit mutationPath line oldLine newLine restoredPath restoredLine =
        sprintf
            "{\n  \"schema\": 2,\n  \"commit\": \"%s\",\n  \"command\": \"%s\",\n  \"mutation\": {\"path\": \"%s\", \"line\": %d, \"old\": \"%s\", \"new\": \"%s\"},\n  \"restored\": {\"path\": \"%s\", \"line\": %d}\n}\n"
            commit command mutationPath line oldLine newLine restoredPath restoredLine

    let private logFile id color extension = sprintf "docs/evidence/sample/mutations/%s.%s.%s" id color extension
    let private descriptorFile id = sprintf "docs/evidence/sample/mutations/%s.json" id

    let private row id spec cite redLink greenLink result =
        // The Mutation cell carries the descriptor coordinate as one code span, as every recorded row does.
        sprintf "| %s | `%s` | %s | %s | %s | %s |\n" id spec cite redLink greenLink result

    let private linkTo target label = sprintf "[%s](%s)" label target
    let private harnessLink id color ext = linkTo (sprintf "sample/mutations/%s.%s.%s" id color ext) color

    let private defaultMarkdown =
        head + table
        + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red"

    let private writeSampleDescriptor root id commit mutationPath line oldLine newLine restoredPath restoredLine =
        write root (descriptorFile id) (descriptorContent commit mutationPath line oldLine newLine restoredPath restoredLine)

    let private setup root document = write root path source; write root sampleDoc document
    let private setupHarness root document =
        setup root document
        writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1

    let private harnessCaseEvidence name expected document redText greenText =
        evidenceName name expected (fun root ->
            setupHarness root document
            redText |> Option.iter (fun text -> write root (logFile "one" "red" "json") text)
            greenText |> Option.iter (fun text -> write root (logFile "one" "green" "json") text)
            scanRules root)

    let private rowCases () =
        let linkCase name target =
            let document =
                head + table
                + row "one" spec "harness:fixture.case" (linkTo target "red") (harnessLink "one" "green" "json") "red"
            let action root =
                setupHarness root document
                write root (logFile "one" "green" "json") (harnessPass "fixture.case")
                scanRules root
            evidenceName name [ "MUT.log-name" ] action

        let notRun name red green result =
            evidenceName name [ "MUT.not-run" ] (fun root ->
                setup root (head + table + row "one" spec "harness:fixture.case" red green result)
                scanRules root)

        [ evidenceName "evidence-guard.canonical-link" [] (fun root ->
              setupHarness root defaultMarkdown
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.pass-uncommitted-logs" [] (fun root ->
              setup root defaultMarkdown
              scanRules root)
          linkCase "evidence-guard.fail-log-name-r0-link" "mutations/one.red.json"
          linkCase "evidence-guard.fail-log-name-dot" "./sample/mutations/one.red.json"
          linkCase "evidence-guard.fail-log-name-parent" "sample/../sample/mutations/one.red.json"
          linkCase "evidence-guard.fail-log-name-absolute" "/sample/mutations/one.red.json"
          linkCase "evidence-guard.fail-log-name-drive" "C:/sample/mutations/one.red.json"
          linkCase "evidence-guard.fail-log-name-url" "https://example.invalid/sample/mutations/one.red.json"
          linkCase "evidence-guard.fail-log-name-anchor" "sample/mutations/one.red.json#L1"
          linkCase "evidence-guard.fail-log-name-wrong-color" "sample/mutations/one.green.json"
          linkCase "evidence-guard.fail-log-name-goal" "other/mutations/one.red.json"
          evidenceName "evidence-guard.fail-log-name-id" [ "MUT.format"; "MUT.log-name"; "MUT.log-name" ] (fun root ->
              let badId = String.replicate 41 "a"
              write root path source
              write root sampleDoc
                  (head + table
                   + row badId spec "harness:fixture.case"
                        (linkTo ("sample/mutations/" + badId + ".red.json") "red")
                        (linkTo ("sample/mutations/" + badId + ".green.json") "green") "red")
              scanRules root)
          harnessCaseEvidence "evidence-guard.fail-log-missing-green" [ "MUT.log-missing" ] defaultMarkdown
              (Some(harnessFail "fixture.case")) None
          notRun "evidence-guard.fail-not-run-cites-log" (harnessLink "one" "red" "json") "not run" "not run"
          notRun "evidence-guard.fail-not-run-invalid-result" "not run" "not run" "pending"
          notRun "evidence-guard.fail-not-run-missing-green" (harnessLink "one" "red" "json") "not run" "red"
          evidenceName "evidence-guard.fail-noncanonical-heading-only" [ "MUT.noncanonical-table" ] (fun root ->
              setup root head; scanRules root)
          evidenceName "evidence-guard.fail-noncanonical-wrong-section"
              [ "MUT.noncanonical-table"; "MUT.noncanonical-table"; "MUT.noncanonical-table" ] (fun root ->
              setupHarness root (table + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red")
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-noncanonical-renamed-column" [ "MUT.noncanonical-table" ] (fun root ->
              setupHarness root (defaultMarkdown + "\n| Change | Log |\n|---|---|\n| fixture | " + harnessLink "one" "red" "json" + " |\n")
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-noncanonical-stray-log-link" [ "MUT.noncanonical-table" ] (fun root ->
              setupHarness root (defaultMarkdown + "\nSee " + harnessLink "one" "red" "json" + ".\n")
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-noncanonical-mutations-link" [ "MUT.noncanonical-table" ] (fun root ->
              setupHarness root (defaultMarkdown + "\nSee [notes](sample/mutations/notes.md).\n")
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          // `zzz.md` sorts after `sample.md`; its log-cell link shares the line number of sample.md's canonical row.
          evidenceName "evidence-guard.fail-noncanonical-cross-file-row" [ "MUT.noncanonical-table" ] (fun root ->
              setupHarness root defaultMarkdown
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              write root "docs/evidence/zzz.md"
                  ("# Notes\n\n| A | B | C | D | E |\n|---|---|---|---|---|\n| a | b | c | "
                   + harnessLink "one" "red" "json" + " | e |\n")
              scanRules root)
          evidenceName "evidence-guard.fail-noncanonical-reference-link" [ "MUT.noncanonical-table"; "MUT.noncanonical-table" ] (fun root ->
              setupHarness root (defaultMarkdown + "\nSee [record].\n\n[record]: sample/mutations/note.red.json\n")
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-noncanonical-link-in-test-cell" [ "MUT.noncanonical-table" ] (fun root ->
              setup root
                  (head + table
                   + row "one" spec (harnessLink "one" "red" "json") "not run" "not run" "not run")
              scanRules root)
          evidenceName "evidence-guard.fail-noncanonical-legacy-canonical" [ "MUT.noncanonical-table" ] (fun root ->
              setupHarness root defaultMarkdown
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              write root legacy (legacyJson [ ("sample.md", "fixture") ] (fun _ -> []))
              scanRules root) ]

    let private logCases () =
        let single name (mutationPath, line, oldLine, newLine, restoredPath, restoredLine) =
            evidenceName name [ "MUT.single-change" ] (fun root ->
                write root path source
                write root sampleDoc
                    (head + table
                     + row "one" (sprintf "%s:%d" mutationPath line) "harness:fixture.case"
                        (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red")
                writeSampleDescriptor root "one" sha mutationPath line oldLine newLine restoredPath restoredLine
                write root (logFile "one" "red" "json") (harnessFail "fixture.case")
                write root (logFile "one" "green" "json") (harnessPass "fixture.case")
                scanRules root)

        let header name restoredPath restoredLine =
            evidenceName name [ "MUT.header-mismatch" ] (fun root ->
                write root path source
                write root sampleDoc
                    (head + table
                     + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red")
                writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" restoredPath restoredLine
                write root (logFile "one" "red" "json") (harnessFail "fixture.case")
                write root (logFile "one" "green" "json") (harnessPass "fixture.case")
                scanRules root)

        let harnessOutcome name expected testName redText greenText =
            let document = head + table + row "one" spec testName (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red"
            harnessCaseEvidence name expected document redText greenText

        let trxRow name expected testName redTrx greenTrx =
            evidenceName name expected (fun root ->
                setup root
                    (head + table
                     + row "one" spec testName (harnessLink "one" "red" "trx") (harnessLink "one" "green" "trx") "red")
                writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
                write root (logFile "one" "red" "trx") redTrx
                write root (logFile "one" "green" "trx") greenTrx
                scanRules root)

        let descriptorRaw name content =
            evidenceName name [ "MUT.format" ] (fun root ->
                setup root defaultMarkdown
                write root (descriptorFile "one") content
                write root (logFile "one" "red" "json") (harnessFail "fixture.case")
                write root (logFile "one" "green" "json") (harnessPass "fixture.case")
                scanRules root)

        [ descriptorRaw "evidence-guard.fail-format-commit"
              "{\"schema\":2,\"commit\":\"1234\",\"command\":\"dotnet fsi build.fsx self-test\",\"mutation\":{\"path\":\".harness/Fixture.fs\",\"line\":1,\"old\":\"let one = 1\",\"new\":\"let one = 9\"},\"restored\":{\"path\":\".harness/Fixture.fs\",\"line\":1}}"
          descriptorRaw "evidence-guard.fail-format-command"
              "{\"schema\":2,\"commit\":\"1111111111111111111111111111111111111111\",\"command\":\"\",\"mutation\":{\"path\":\".harness/Fixture.fs\",\"line\":1,\"old\":\"let one = 1\",\"new\":\"let one = 9\"},\"restored\":{\"path\":\".harness/Fixture.fs\",\"line\":1}}"
          descriptorRaw "evidence-guard.fail-format-missing-mutation"
              "{\"schema\":2,\"commit\":\"1111111111111111111111111111111111111111\",\"command\":\"dotnet fsi build.fsx self-test\",\"restored\":{\"path\":\".harness/Fixture.fs\",\"line\":1}}"
          descriptorRaw "evidence-guard.fail-format-schema"
              "{\"schema\":1,\"commit\":\"1111111111111111111111111111111111111111\",\"command\":\"dotnet fsi build.fsx self-test\",\"mutation\":{\"path\":\".harness/Fixture.fs\",\"line\":1,\"old\":\"let one = 1\",\"new\":\"let one = 9\"},\"restored\":{\"path\":\".harness/Fixture.fs\",\"line\":1}}"
          descriptorRaw "evidence-guard.fail-format-missing-old"
              "{\"schema\":2,\"commit\":\"1111111111111111111111111111111111111111\",\"command\":\"dotnet fsi build.fsx self-test\",\"mutation\":{\"path\":\".harness/Fixture.fs\",\"line\":1,\"new\":\"let one = 9\"},\"restored\":{\"path\":\".harness/Fixture.fs\",\"line\":1}}"
          single "evidence-guard.fail-single-change-same" (path, 1, "let one = 1", "let one = 1", path, 1)
          single "evidence-guard.fail-single-change-absolute" ("/.harness/Fixture.fs", 1, "let one = 1", "let one = 9", "/.harness/Fixture.fs", 1)
          single "evidence-guard.fail-single-change-parent" (".harness/../Fixture.fs", 1, "let one = 1", "let one = 9", ".harness/../Fixture.fs", 1)
          header "evidence-guard.fail-header-mismatch-restored-path" path 2
          header "evidence-guard.fail-header-mismatch-restored-line" (path + ".other") 1
          harnessOutcome "evidence-guard.fail-red-not-failed-harness" [ "MUT.red-not-failed" ] "harness:fixture.case"
              (Some(harnessCase "fixture.case" true)) (Some(harnessPass "fixture.case"))
          harnessOutcome "evidence-guard.fail-green-not-passed-harness" [ "MUT.green-not-passed" ] "harness:fixture.case"
              (Some(harnessFail "fixture.case")) (Some(harnessCase "fixture.case" false))
          // `self-test` writes a skipped case as passed=false, notRun=true: it proves neither outcome.
          harnessOutcome "evidence-guard.fail-red-not-run-harness" [ "MUT.red-not-failed" ] "harness:fixture.case"
              (Some(harnessJson [ "{\"name\":\"fixture.case\",\"passed\":false,\"notRun\":true,\"rule\":\"\",\"rules\":[],\"detail\":\"not run (no cache)\"}" ]))
              (Some(harnessPass "fixture.case"))
          harnessOutcome "evidence-guard.fail-harness-json-case" [ "MUT.format" ] "harness:fixture.case"
              (Some(harnessJson [ "{\"name\":\"fixture.case\",\"rule\":\"\",\"rules\":[],\"detail\":\"expected\"}" ]))
              (Some(harnessPass "fixture.case"))
          harnessOutcome "evidence-guard.fail-harness-json-duplicate-case" [ "MUT.format" ] "harness:fixture.case"
              (Some(harnessJson [ harnessCaseJson "fixture.case" false "" [] "one"; harnessCaseJson "fixture.case" true "" [] "" ]))
              (Some(harnessPass "fixture.case"))
          harnessOutcome "evidence-guard.fail-test-name-harness"
              [ "MUT.green-not-passed"; "MUT.red-not-failed"; "MUT.test-name" ] "harness:fixture.other"
              (Some(harnessFail "fixture.case")) (Some(harnessPass "fixture.case"))
          trxRow "evidence-guard.fail-green-not-passed-trx" [ "MUT.green-not-passed" ] "Ns.Class.Method"
              (trxOne "Ns.Class" "Method" "Failed" "boom")
              (trx [ ("id1", "Ns.Class", "Method", "Passed", ""); ("id2", "Ns.Class", "Other", "Failed", "boom") ])
          trxRow "evidence-guard.fail-green-not-passed-trx-aborted" [ "MUT.green-not-passed" ] "Ns.Class.Method"
              (trxOne "Ns.Class" "Method" "Failed" "boom")
              (trxWith (Some "Aborted") [ ("id1", "Ns.Class", "Method", "Passed", "") ])
          trxRow "evidence-guard.fail-red-not-failed-trx" [ "MUT.red-not-failed" ] "Ns.Class.Method"
              (trx [ ("id1", "Ns.Class", "Method", "Passed", "") ])
              (trxOne "Ns.Class" "Method" "Passed" "")
          trxRow "evidence-guard.fail-test-name-class" [ "MUT.test-name"; "MUT.red-not-failed" ] "Ns.Class.Method"
              (trxOne "Ns.OtherClass" "Method" "Failed" "boom")
              (trxOne "Ns.Class" "Method" "Passed" "")
          trxRow "evidence-guard.fail-trx-test-name"
              [ "MUT.green-not-passed"; "MUT.red-not-failed"; "MUT.test-name" ] "Ns.Class.Method(2)"
              (trxOne "Ns.Class" "Method(1)" "Failed" "boom")
              (trxOne "Ns.Class" "Method(1)" "Passed" "")
          trxRow "evidence-guard.pass-trx-display-name" [] "Ns.Class.Method(1)"
              (trxOne "Ns.Class" "Method(1)" "Failed" "boom")
              (trxOne "Ns.Class" "Method(1)" "Passed" "")
          evidenceName "evidence-guard.fail-trx-missing" [ "MUT.log-missing" ] (fun root ->
              setup root
                  (head + table
                   + row "one" spec "Ns.Class.Method" (harnessLink "one" "red" "trx") (harnessLink "one" "green" "trx") "red")
              writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
              write root (logFile "one" "green" "trx") (trxOne "Ns.Class" "Method" "Passed" "")
              scanRules root)
          evidenceName "evidence-guard.fail-harness-json-schema" [ "MUT.format" ] (fun root ->
              setupHarness root defaultMarkdown
              write root (logFile "one" "red" "json") "{\"schema\":2,\"cases\":[]}\n"
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-harness-json-cases" [ "MUT.format" ] (fun root ->
              setupHarness root defaultMarkdown
              write root (logFile "one" "red" "json") "{\"schema\":1,\"cases\":[]}\n"
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-harness-json-parse" [ "MUT.format" ] (fun root ->
              setupHarness root defaultMarkdown
              write root (logFile "one" "red" "json") "not json"
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-trx-counters" [ "MUT.format" ] (fun root ->
              setup root
                  (head + table
                   + row "one" spec "Ns.Class.Method" (harnessLink "one" "red" "trx") (harnessLink "one" "green" "trx") "red")
              writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
              write root (logFile "one" "red" "trx")
                  "<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><ResultSummary /></TestRun>"
              write root (logFile "one" "green" "trx") (trxOne "Ns.Class" "Method" "Passed" "")
              scanRules root)
          evidenceName "evidence-guard.fail-trx-parse" [ "MUT.format" ] (fun root ->
              setup root
                  (head + table
                   + row "one" spec "Ns.Class.Method" (harnessLink "one" "red" "trx") (harnessLink "one" "green" "trx") "red")
              writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
              write root (logFile "one" "red" "trx") "<TestRun>"
              write root (logFile "one" "green" "trx") (trxOne "Ns.Class" "Method" "Passed" "")
              scanRules root)
          evidenceName "evidence-guard.fail-size-v2" [ "MUT.size" ] (fun root ->
              setupHarness root defaultMarkdown
              write root (logFile "one" "red" "json") (harnessJson [ harnessCaseJson "fixture.case" false "" [] (String.replicate 300000 "x") ])
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-mutation-cell-v2" [ "MUT.mutation-cell" ] (fun root ->
              setup root
                  (head + table
                   + row "one" "changes the value" "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red")
              writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-commit-unknown-v2" [ "MUT.commit-unknown" ] (fun root ->
              setup root defaultMarkdown
              writeSampleDescriptor root "one" sha path 1 "let one = 9" "let one = 10" path 1
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-old-text-v2" [ "MUT.old-text" ] (fun root ->
              write root legacy (legacyJson [] (fun _ -> []))
              write root path "let value = 2\n"
              init root
              write root sampleDoc defaultMarkdown
              write root (descriptorFile "one") (descriptorContent "PLACEHOLDER_COMMIT" path 1 "let value = 1" "let value = 9" path 1)
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              let sourceCommit = commit root "chore: source"
              let descriptor = descriptorContent sourceCommit path 1 "let value = 1" "let value = 9" path 1
              write root (descriptorFile "one") descriptor
              commit root "chore: evidence" |> ignore
              scanRules root) ]

    let private pair root first second annotate sameMutation =
        let secondSpec = if sameMutation then spec else path + ":2"
        let secondLine = if sameMutation then 1 else 2
        let secondOld = if sameMutation then "let one = 1" else "let two = 2"
        let result next = if annotate then "red; shared-signature: " + next else "red"
        let proof id coordinate next = row id coordinate "harness:fixture.case" (harnessLink id "red" "json") (harnessLink id "green" "json") (result next)
        setup root (head + table + proof "one" spec "two" + proof "two" secondSpec "one")
        writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
        write root (logFile "one" "red" "json") first
        write root (logFile "one" "green" "json") (harnessPass "fixture.case")
        write root (descriptorFile "two")
            (descriptorContent sha path secondLine secondOld "let replacement = 8" path secondLine)
        write root (logFile "two" "red" "json") second
        write root (logFile "two" "green" "json") (harnessPass "fixture.case")

    let private signatureCases () =
        let duplicate = [ "MUT.duplicate-output"; "MUT.duplicate-output" ]
        let check name expected first second annotated sameMutation =
            evidenceName name expected (fun root -> pair root first second annotated sameMutation; scanRules root)

        [ check "evidence-guard.distinct-assertions" []
              (harnessJson [ harnessCaseJson "fixture.case" false "assert" [] "one" ])
              (harnessJson [ harnessCaseJson "fixture.case" false "assert" [] "two" ]) false false
          check "evidence-guard.fail-duplicate-output-harness" duplicate (harnessFail "fixture.case") (harnessFail "fixture.case") false false
          check "evidence-guard.fail-duplicate-output-reordered" duplicate
              (harnessJson [ harnessCaseJson "fixture.case" false "" [] "one"; harnessCaseJson "fixture.other" false "" [] "two" ])
              (harnessJson [ harnessCaseJson "fixture.other" false "" [] "two"; harnessCaseJson "fixture.case" false "" [] "one" ])
              false false
          check "evidence-guard.fail-shared-signature-group" duplicate
              (harnessJson [ harnessCaseJson "fixture.case" false "" [] "one"; harnessCaseJson "fixture.other" false "" [] "two" ])
              (harnessJson [ harnessCaseJson "fixture.case" false "" [] "one"; harnessCaseJson "fixture.other" false "" [] "two" ])
              true false
          check "evidence-guard.fail-shared-signature-same-mutation" duplicate (harnessFail "fixture.case") (harnessFail "fixture.case") true true
          evidenceName "evidence-guard.fail-shared-signature-self" duplicate (fun root ->
              pair root (harnessFail "fixture.case") (harnessFail "fixture.case") false false
              let document =
                  head + table
                  + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red; shared-signature: one"
                  + row "two" (path + ":2") "harness:fixture.case" (harnessLink "two" "red" "json") (harnessLink "two" "green" "json") "red; shared-signature: two"
              write root sampleDoc document
              scanRules root)
          evidenceName "evidence-guard.fail-shared-signature-unknown"
              [ "MUT.duplicate-output"; "MUT.not-run"; "MUT.orphan-log"; "MUT.orphan-log"; "MUT.orphan-log" ] (fun root ->
              pair root (harnessFail "fixture.case") (harnessFail "fixture.case") false false
              let document =
                  head + table
                  + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red; shared-signature: three"
                  + row "two" (path + ":2") "harness:fixture.case" (harnessLink "two" "red" "json") (harnessLink "two" "green" "json") "red; shared-signature: one"
              write root sampleDoc document
              scanRules root)
          evidenceName "evidence-guard.fail-shared-signature-lone" [ "MUT.duplicate-output" ] (fun root ->
              let first = harnessJson [ harnessCaseJson "fixture.case" false "assert" [] "one" ]
              let second = harnessJson [ harnessCaseJson "fixture.case" false "assert" [] "two" ]
              pair root first second false false
              let document =
                  head + table
                  + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red; shared-signature: two"
                  + row "two" (path + ":2") "harness:fixture.case" (harnessLink "two" "red" "json") (harnessLink "two" "green" "json") "red"
              write root sampleDoc document
              scanRules root)
          evidenceName "evidence-guard.fail-shared-signature-unknown-lone"
              [ "MUT.not-run"; "MUT.orphan-log"; "MUT.orphan-log"; "MUT.orphan-log" ] (fun root ->
              setupHarness root
                  (head + table
                   + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red; shared-signature: zzz")
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              scanRules root)
          "evidence-guard.shared-signature", [], lazy (
              temporary (fun root ->
                  let first = harnessFail "fixture.case"
                  let second = harnessFail "fixture.case"
                  pair root first second true false
                  let document = head + table
                                + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red; shared-signature: two"
                                + row "two" (path + ":2") "harness:fixture.case" (harnessLink "two" "red" "json") (harnessLink "two" "green" "json") "red; shared-signature: one"
                  write root sampleDoc document
                  let rules = scanRules root
                  let notes = EvidenceGuard.notes root
                  let hasNote = List.contains "INFO shared-signature one, two" notes
                  rules = [] && hasNote, sprintf "rules=%A notes=%A" rules notes))
          evidenceName "evidence-guard.fail-shared-signature-cross-file" duplicate (fun root ->
              setup root
                  (head + table
                   + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red; shared-signature: two")
              writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
              write root "docs/evidence/other.md"
                  (head + table
                   + row "two" (path + ":2") "harness:fixture.case" "[red](other/mutations/two.red.json)" "[green](other/mutations/two.green.json)" "red; shared-signature: one")
              write root "docs/evidence/other/mutations/two.json" (descriptorContent sha path 2 "let two = 2" "let replacement = 8" path 2)
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              write root "docs/evidence/other/mutations/two.red.json" (harnessFail "fixture.case")
              write root "docs/evidence/other/mutations/two.green.json" (harnessPass "fixture.case")
              scanRules root)
          evidenceName "evidence-guard.fail-shared-signature-other-rule"
              [ "MUT.duplicate-output"; "MUT.duplicate-output"; "MUT.green-not-passed" ] (fun root ->
              setup root
                  (head + table
                   + row "one" spec "harness:fixture.case" (harnessLink "one" "red" "json") (harnessLink "one" "green" "json") "red; shared-signature: two"
                   + row "two" (path + ":2") "harness:fixture.case" (harnessLink "two" "red" "json") (harnessLink "two" "green" "json") "red; shared-signature: one")
              writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
              write root (descriptorFile "two") (descriptorContent sha path 2 "let two = 2" "let replacement = 8" path 2)
              write root (logFile "one" "red" "json") (harnessFail "fixture.case")
              write root (logFile "one" "green" "json") (harnessPass "fixture.case")
              write root (logFile "two" "red" "json") (harnessFail "fixture.case")
              write root (logFile "two" "green" "json") (harnessCase "fixture.case" false)
              scanRules root) ]

    let private legacyCases () =
        let tryEntry name expected entry baseEntries headEntries atHead title =
            evidenceName name expected (fun root ->
                init root
                write root legacy (legacyJson baseEntries (fun _ -> []))
                write root "goals/0042-x.md" "# Fixture goal\n\nStatus: Done\n"
                write root "docs/design.md" "| Goal | Status |\n|---|---|\n| [0042](../goals/0042-x.md) | Done |\n"
                write root ".harness/evidence-frozen.txt" "0042-x\n"
                if atHead = "" then write root ("docs/evidence/" + entry) "# legacy\n"
                let baseCommit = commit root title
                if atHead <> "" then write root ("docs/evidence/" + entry) atHead
                write root legacy (legacyJson headEntries (fun _ -> []))
                Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
                scanRules root)

        let bootstrapLegacyWith name expected include0004 rejectedFor change =
            evidenceName name expected (fun root ->
                let historical =
                    [ "0001-walking-skeleton.md", "0001"
                      "0002-harness-completion.md", "0002"
                      "0003-github-auth-token-lifecycle.md", "0003"
                      "0019-m365-broker-chain-winrt.md", "0019"
                      "0002b-test-egress-guard.md", "0002b" ]
                let all = if include0004 then historical @ [ ("0004-config-catalog-operator-routes.md", "0004") ] else historical
                init root
                write root ".harness/evidence-frozen.txt" ""
                for filename, id in all do
                    write root ("docs/evidence/" + filename) "# Pre-format evidence\n"
                    let stem = Path.GetFileNameWithoutExtension filename
                    write root ("goals/" + filename) "# Fixture goal\n\nStatus: Done\n"
                    commit root (sprintf "feat: Goal %s fixture (#1)" id) |> ignore
                    File.AppendAllText(Path.Combine(root, ".harness/evidence-frozen.txt"), stem + "\n")
                write root "docs/evidence/m365-auth-aot-spike.md" "# Legacy spike\n"
                write root "docs/evidence/extra.md" "# Not on the bootstrap list\n"
                let rows = all |> List.map (fun (filename, id) -> sprintf "| [%s](../goals/%s) | Done |" id filename)
                write root "docs/design.md" ("| Goal | Status |\n|---|---|\n" + String.concat "\n" rows + "\n")
                let basis = commit root "chore: bootstrap base"
                let entries = (List.map fst all @ [ "m365-auth-aot-spike.md" ]) |> change
                write root legacy (legacyJson (entries |> List.map (fun filename -> filename, "fixture")) rejectedFor)
                Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", basis)
                scanRules root)

        let bootstrapLegacy name expected change = bootstrapLegacyWith name expected false (fun _ -> []) change

        [ tryEntry "evidence-guard.fail-legacy-entry"
              [ "MUT.legacy-entry"; "MUT.legacy-entry" ] "sample.md" [ ("sample.md", "fixture") ] [ ("sample.md", "") ] "" "chore: base"
          tryEntry "evidence-guard.fail-legacy-entry-new-file"
              [ "MUT.legacy-entry"; "MUT.legacy-entry" ] "sample.md" [ ("sample.md", "fixture") ] [ ("sample.md", "fixture") ] "# on the branch\n" "chore: base"
          tryEntry "evidence-guard.fail-legacy-entry-unmerged-goal"
              [ "MUT.legacy-entry" ] "0042-x.md" [ ("0042-x.md", "fixture") ] [ ("0042-x.md", "fixture") ] "" "chore: base"
          tryEntry "evidence-guard.fail-legacy-entry-appended"
              [ "MUT.legacy-entry" ] "0042-x.md" [] [ ("0042-x.md", "fixture") ] "" "feat: Goal 0042 fixture (#9)"
          tryEntry "evidence-guard.legacy-admitted"
              [] "0042-x.md" [ ("0042-x.md", "fixture") ] [ ("0042-x.md", "fixture") ] "" "feat: Goal 0042 fixture (#9)"
          evidenceName "evidence-guard.legacy-removal" [] (fun root ->
              init root
              write root legacy (legacyJson [ ("sample.md", "fixture") ] (fun _ -> []))
              write root "docs/evidence/sample.md" "# Legacy\n"
              let baseCommit = commit root "chore: base"
              write root legacy (legacyJson [] (fun _ -> []))
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
              scanRules root)
          evidenceName "evidence-guard.legacy-unresolved-existing" [] (fun root ->
              write root legacy (legacyJson [ ("0042-x.md", "fixture") ] (fun _ -> []))
              write root "docs/evidence/0042-x.md" "# Legacy\n"
              scanRules root)
          evidenceName "evidence-guard.fail-legacy-unresolved-missing" [ "MUT.legacy-entry" ] (fun root ->
              write root legacy (legacyJson [ ("0042-x.md", "fixture") ] (fun _ -> []))
              scanRules root)
          bootstrapLegacy "evidence-guard.legacy-bootstrap" [] id
          bootstrapLegacy "evidence-guard.fail-legacy-bootstrap-extra"
              [ "MUT.legacy-entry"; "MUT.legacy-entry" ] (fun entries -> "extra.md" :: entries)
          bootstrapLegacy "evidence-guard.fail-legacy-bootstrap-missing" [ "MUT.legacy-entry" ] List.tail
          bootstrapLegacyWith "evidence-guard.legacy-bootstrap-0004-fallback" [] true
              (fun name -> if name = "0004-config-catalog-operator-routes.md" then [ "MUT.format" ] else []) id
          bootstrapLegacyWith "evidence-guard.fail-legacy-bootstrap-0004-reason" [ "MUT.legacy-entry" ] true (fun _ -> []) id
          evidenceName "evidence-guard.lowercase-goal-not-merged" [] (fun root ->
              write root legacy (legacyJson [] (fun _ -> []))
              write root "goals/0042-x.md" "# Fixture goal\n\nStatus: Ready\n"
              write root "docs/design.md" "# design\n\n| Goal | Status |\n|---|---|\n| [0042](../goals/0042-x.md) | Ready |\n"
              init root
              let head = commit root "feat: goal 0042 x (#9)"
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", head)
              scanRules root)
          evidenceName "evidence-guard.fail-lifecycle-case" [ "MUT.lifecycle" ] (fun root ->
              write root "goals/0042-x.md" "# Fixture goal\n\nStatus: done (note)\n"
              scanRules root)
          evidenceName "evidence-guard.fail-lifecycle-table-case" [ "MUT.lifecycle" ] (fun root ->
              write root "goals/0042-x.md" "# Fixture goal\n\nStatus: Ready\n"
              write root "docs/design.md" "| Goal | Status |\n|---|---|\n| [42](../goals/0042-x.md) | done |\n"
              scanRules root)
          evidenceName "evidence-guard.fail-base-unrelated-history" [ "MUT.base-unresolved" ] (fun root ->
              init root
              write root "README.md" "base\n"
              let baseCommit = commit root "chore: base"
              git root [ "switch"; "--orphan"; "unrelated" ] |> ignore
              write root "README.md" "unrelated\n"
              commit root "chore: unrelated" |> ignore
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
              scanRules root) ]

    let private frozenV2Cases () =
        let setupFrozen (root: string) =
            write root ".harness/evidence-frozen.txt" "sample\n"
            write root "goals/sample.md" "# Sample\n\nStatus: Done\n"
            write root "docs/design.md" "| Goal | Status |\n|---|---|\n| [sample](../goals/sample.md) | Done |\n"
            write root legacy (legacyJson [] (fun _ -> []))
            setup root defaultMarkdown
            writeSampleDescriptor root "one" sha path 1 "let one = 1" "let one = 9" path 1
            write root (logFile "one" "red" "json") (harnessFail "fixture.case")
            write root (logFile "one" "green" "json") (harnessPass "fixture.case")
            init root
            let baseCommit = commit root "chore: base"
            Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)

        [ evidenceName "evidence-guard.pass-frozen-v2" [] (fun root ->
              setupFrozen root
              scanRules root)
          evidenceName "evidence-guard.fail-frozen-v2-missing-descriptor" [ "MUT.log-missing" ] (fun root ->
              setupFrozen root
              File.Delete(Path.Combine(root, descriptorFile "one"))
              scanRules root) ]

    let private v1Cases () =
        let manifestFor (root: string) (paths: string list) =
            let entries =
                paths
                |> List.map (fun relative ->
                    let full = Path.Combine(root, relative)
                    let hash = EvidenceResults.fileSha256 full |> Option.defaultValue ""
                    sprintf "    \"%s\": \"%s\"" relative hash)
                |> String.concat ",\n"
            sprintf "{\n  \"schema\": 1,\n  \"files\": {\n%s\n  }\n}\n" entries

        let writeV1 root name content =
            write root legacy (legacyJson [ ("m365-auth-aot-spike.md", "fixture") ] (fun _ -> []))
            write root "docs/evidence/m365-auth-aot-spike.md" "# Legacy\n"
            let relative = sprintf "docs/evidence/m365-auth-aot-spike/mutations/%s.txt" name
            write root relative content
            relative

        let tamperHead name mutate =
            evidenceName name [ "MUT.v1-tampered" ] (fun root ->
                init root
                let red = writeV1 root "v1.red" "one\n"
                let green = writeV1 root "v1.green" "two\n"
                write root EvidenceResults.manifestPath (manifestFor root [ red; green ])
                let baseCommit = commit root "chore: base"
                mutate root red
                commit root ("chore: " + name) |> ignore
                write root red "one\n"
                Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
                scanRules root)

        [ evidenceName "evidence-guard.fail-v1-tampered" [ "MUT.v1-tampered" ] (fun root ->
              let red = writeV1 root "v1.red" "one\n"
              let green = writeV1 root "v1.green" "two\n"
              write root EvidenceResults.manifestPath (manifestFor root [ red; green ])
              write root red "one\ntampered\n"
              scanRules root)
          tamperHead "evidence-guard.fail-v1-tampered-head-edit" (fun root red -> write root red "one\ncommitted-tamper\n")
          tamperHead "evidence-guard.fail-v1-tampered-head-deleted" (fun root red -> File.Delete(Path.Combine(root, red)))
          evidenceName "evidence-guard.fail-v1-new" [ "MUT.v1-new" ] (fun root ->
              let red = writeV1 root "v1.red" "one\n"
              write root EvidenceResults.manifestPath (manifestFor root [ red ])
              writeV1 root "extra.red" "extra\n" |> ignore
              scanRules root)
          evidenceName "evidence-guard.fail-v1-manifest" [ "MUT.v1-manifest" ] (fun root ->
              init root
              let red = writeV1 root "v1.red" "one\n"
              write root EvidenceResults.manifestPath (manifestFor root [ red ])
              let baseCommit = commit root "chore: base"
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
              let manifest = Path.Combine(root, EvidenceResults.manifestPath)
              File.AppendAllText(manifest, "\n")
              scanRules root)
          evidenceName "evidence-guard.pass-v1-manifest" [] (fun root ->
              let red = writeV1 root "v1.red" "one\n"
              write root EvidenceResults.manifestPath (manifestFor root [ red ])
              scanRules root) ]

    let private evidenceBaseCases () =
        [ "evidence-base.env-wins", [], lazy (
            temporary (fun root ->
              write root "README.md" "fixture\n"
              init root
              let first = commit root "chore: one"
              write root "README.md" "fixture two\n"
              let second = commit root "chore: two"
              git root [ "update-ref"; "refs/remotes/origin/main"; second ] |> ignore
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", first)
              let baseInfo = EvidenceLifecycle.resolveBase root
              let ok = baseInfo.BaseCommit = Some first && baseInfo.MergeBase = Some first && baseInfo.Source = "env" && not baseInfo.Unresolved
              ok, sprintf "base=%A" baseInfo))
          "evidence-base.mutation-override", [], lazy (
            temporary (fun root ->
              write root "README.md" "fixture\n"
              init root
              let first = commit root "chore: one"
              write root "README.md" "fixture two\n"
              let second = commit root "chore: two"
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", first)
              Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", second)
              let baseInfo = EvidenceLifecycle.resolveBase root
              let ok = baseInfo.BaseCommit = Some second && baseInfo.MergeBase = Some second && baseInfo.Source = "env" && not baseInfo.Unresolved
              ok, sprintf "base=%A" baseInfo))
          "evidence-base.unset-warn", [], lazy (
            temporary (fun root ->
              write root "README.md" "fixture\n"
              init root
              commit root "chore: trunk" |> ignore
              git root [ "branch"; "-M"; "trunk" ] |> ignore
              let baseInfo = EvidenceLifecycle.resolveBase root
              let frozen, _ = EvidenceLifecycle.frozenFor root baseInfo
              let summary = EvidenceGuard.summary root
              let rules = scanRules root
              let ok = baseInfo.Unresolved && baseInfo.MergeBase.IsNone && frozen.IsEmpty && rules.IsEmpty
              ok, summary)) ]

    let private primitiveCases () =
        [ ("scrape.stem-id", [], lazy (
              let directory = Directory.CreateTempSubdirectory("ghcp-stem-")
              try
                  File.WriteAllText(Path.Combine(directory.FullName, "0002d-1-suffix.md"), "# Fixture goal\n\nStatus: Done\n")

                  let id =
                      match Repo.enumeratePaths directory.FullName [] [ ".md" ] with
                      | path :: _ -> EvidenceLifecycle.stemId path
                      | [] -> ""

                  id = "0002d", id
              finally
                  directory.Delete(true))) ]

    let primitiveCaseNames = [ "scrape.stem-id" ]

    let cases root =
        rowCases ()
        @ logCases ()
        @ signatureCases ()
        @ legacyCases ()
        @ frozenV2Cases ()
        @ v1Cases ()
        @ evidenceBaseCases ()
        @ primitiveCases ()

    let provesPass name =
        List.contains name
            [ "evidence-guard.canonical-link"; "evidence-guard.distinct-assertions"
              "evidence-guard.shared-signature"; "evidence-guard.legacy-admitted"
              "evidence-guard.pass-trx-display-name"; "evidence-guard.pass-v1-manifest"
              "evidence-guard.pass-frozen-v2"; "evidence-guard.pass-uncommitted-logs" ]
