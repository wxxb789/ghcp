namespace Ghcp.Harness

module SelfTestEvidence =

    open System
    open System.IO

    let private write root relative (content: string) =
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

    let private git root args =
        let result = Proc.runCapture root Repo.cleanGitEnvironment (Some(TimeSpan.FromSeconds 30.0)) "git" args
        if result.ExitCode <> 0 then failwith result.Stderr
        result.Stdout.Trim()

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

    let private scan root =
        EvidenceGuard.scan root |> List.map (fun finding -> finding.Rule) |> List.sort

    let private evidence name expected action =
        "evidence-guard." + name, List.distinct expected, lazy (
            let actual = temporary action
            actual = List.sort expected, sprintf "expected %A; got %A" expected actual)

    let private head = "## Mutation proofs\n\n"
    let private table =
        "| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n"
    let private markdown = "docs/evidence/sample.md"
    let private legacy = ".harness/evidence-legacy.txt"
    let private path = ".harness/Fixture.fs"
    let private command = "dotnet fsi build.fsx self-test"
    let private tunit = "dotnet test -- --treenode-filter \"/*/Ns/Class/*\" --output detailed"
    let private sha = String.replicate 40 "1"
    let private source = "let one = 1\nlet two = 2\n"
    let private failing = "FAIL fixture.case\n"
    let private passing = "PASS fixture.case\n"
    let private harnessFail = "SELF-TEST: FAIL\n"
    let private harnessPass = "SELF-TEST: PASS (1 cases)\n"
    let private failingLog = failing + harnessFail
    let private passingLog = passing + harnessPass
    let private tunitSummary failed total succeeded skipped =
        sprintf "Test run summary: %s!\n  total: %d\n  failed: %d\n  succeeded: %d\n  skipped: %d\n"
            (if failed > 0 then "Failed" else "Passed") total failed succeeded skipped
    let private tunitFailed = tunitSummary 1 1 0 0
    let private tunitPassed = tunitSummary 0 1 1 0
    let private link id color = sprintf "[%s](sample/mutations/%s.%s.txt)" color id color
    let private row id spec cite red green result =
        sprintf "| %s | %s | %s | %s | %s | %s |\n" id spec cite red green result
    let private normalRow id spec = row id spec "harness:fixture.case" (link id "red") (link id "green") "red"
    let private logPath id color = sprintf "docs/evidence/sample/mutations/%s.%s.txt" id color
    let private red spec old next output =
        sprintf "commit: %s\ncommand: %s\nmutation: %s\n- %s\n+ %s\n%s" sha command spec old next output
    let private green spec output = sprintf "commit: %s\ncommand: %s\nrestored: %s\n%s" sha command spec output
    let private spec = path + ":1"
    let private redLog = red spec "let one = 1" "let one = 9" failingLog
    let private greenLog = green spec passingLog
    let private doc = head + table + normalRow "one" spec
    let private setup root document redText greenText =
        write root path source
        write root markdown document
        redText |> Option.iter (write root (logPath "one" "red"))
        greenText |> Option.iter (write root (logPath "one" "green"))
    let private rule name expected document redText greenText =
        evidence name expected (fun root -> setup root document redText greenText; scan root)
    let private editRed name ruleId (old: string) (replacement: unit -> string) =
        evidence name [ ruleId ] (fun root ->
            setup root doc (Some(redLog.Replace(old, replacement ()))) (Some greenLog)
            scan root)
    let private editGreen name ruleId (old: string) (replacement: string) =
        rule name [ ruleId ] doc (Some redLog) (Some(greenLog.Replace(old, replacement)))
    let private tunitCase name expected cite redOutput greenOutput =
        rule name expected
            (head + table + row "one" spec cite (link "one" "red") (link "one" "green") "red")
            (Some((red spec "let one = 1" "let one = 9" redOutput).Replace(command, tunit)))
            (Some((green spec greenOutput).Replace(command, tunit)))

    let private rowCases () =
        let linkCase name target =
            rule name [ "MUT.log-name" ] (doc.Replace(link "one" "red", "[red](" + target + ")")) None (Some greenLog)
        let notRun name a b result =
            rule name [ "MUT.not-run" ] (head + table + row "one" spec "harness:fixture.case" a b result) None None
        [ rule "canonical-link" [] doc (Some redLog) (Some greenLog)
          linkCase "fail-log-name-r0-link" "mutations/one.red.txt"
          linkCase "fail-log-name-dot" "./sample/mutations/one.red.txt"
          linkCase "fail-log-name-parent" "sample/../sample/mutations/one.red.txt"
          linkCase "fail-log-name-absolute" "/sample/mutations/one.red.txt"
          linkCase "fail-log-name-drive" "C:/sample/mutations/one.red.txt"
          linkCase "fail-log-name-url" "https://example.invalid/sample/mutations/one.red.txt"
          linkCase "fail-log-name-anchor" "sample/mutations/one.red.txt#L1"
          linkCase "fail-log-name-wrong-color" "sample/mutations/one.green.txt"
          linkCase "fail-log-name-goal" "other/mutations/one.red.txt"
          evidence "fail-log-name-id" [ "MUT.log-name"; "MUT.log-name"; "MUT.orphan-log"; "MUT.orphan-log" ] (fun root ->
              write root path source
              write root markdown
                  (head + table + row "_one" spec "harness:fixture.case" (link "_one" "red") (link "_one" "green") "red")
              write root (logPath "_one" "red") (red spec "let one = 1" "let one = 9" failingLog)
              write root (logPath "_one" "green") (green spec passingLog)
              scan root)
          rule "two-cites" []
              (head + table + row "one" spec "harness:fixture.one; harness:fixture.two"
                  (link "one" "red") (link "one" "green") "red")
              (Some(red spec "let one = 1" "let one = 9" "FAIL fixture.one\nFAIL fixture.two\nSELF-TEST: FAIL\n"))
              (Some(green spec "PASS fixture.one\nPASS fixture.two\nSELF-TEST: PASS (2 cases)\n"))
          let caseName = "bypass.egress-guard/fail-single-quote-tunit"
          rule "harness-case-grammar-qualified" []
              (head + table + row "one" spec ("harness:" + caseName) (link "one" "red") (link "one" "green") "red")
              (Some(red spec "let one = 1" "let one = 9" (sprintf "FAIL %s\tfixture diagnostic\n%s" caseName harnessFail)))
              (Some(green spec (sprintf "PASS %s\n%s" caseName harnessPass)))
          "evidence-guard.harness-case-grammar-invalid", [], lazy (
              let malformed = [ "foo//bar"; "/foo"; "foo/"; "foo/../bar" ]
              let acceptedCites =
                  malformed |> List.filter (fun name -> (EvidenceLog.parseCite ("harness:" + name)).Valid)
              let acceptedResults =
                  [| for name in malformed do
                         yield "FAIL " + name + " fixture diagnostic"
                         yield "PASS " + name |]
                  |> EvidenceLog.harnessResults
              acceptedCites.IsEmpty && acceptedResults.IsEmpty,
              sprintf "accepted malformed cites %A; accepted malformed results %A" acceptedCites acceptedResults)
          rule "fail-log-missing-green" [ "MUT.log-missing" ] doc (Some redLog) None
          notRun "fail-not-run-cites-log" (link "one" "red") "not run" "not run"
          notRun "fail-not-run-invalid-result" "not run" "not run" "pending"
          notRun "fail-not-run-missing-green" (link "one" "red") "not run" "red"
          rule "fail-noncanonical-heading-only" [ "MUT.noncanonical-table" ] head None None
          rule "fail-noncanonical-wrong-section"
              [ "MUT.noncanonical-table"; "MUT.noncanonical-table"; "MUT.noncanonical-table" ]
              (table + normalRow "one" spec) (Some redLog) (Some greenLog)
          rule "fail-noncanonical-renamed-column" [ "MUT.noncanonical-table" ]
              (doc + "\n| Change | Log |\n|---|---|\n| fixture | " + link "one" "red" + " |\n") (Some redLog) (Some greenLog)
          rule "fail-noncanonical-stray-log-link" [ "MUT.noncanonical-table" ]
              (doc + "\nSee " + link "one" "red" + ".\n") (Some redLog) (Some greenLog)
          rule "fail-noncanonical-mutations-link" [ "MUT.noncanonical-table" ]
              (doc + "\nSee [notes](sample/mutations/notes.md).\n") (Some redLog) (Some greenLog)
          rule "fail-noncanonical-reference-link" [ "MUT.noncanonical-table" ]
              (doc + "\nSee [record].\n\n[record]: sample/mutations/one.red.txt\n") (Some redLog) (Some greenLog)
          rule "fail-noncanonical-link-in-test-cell" [ "MUT.noncanonical-table" ]
              (head + table + row "one" spec (link "one" "red") "not run" "not run" "not run") None None
          evidence "fail-noncanonical-legacy-canonical" [ "MUT.noncanonical-table" ] (fun root ->
              setup root doc (Some redLog) (Some greenLog)
              write root legacy "sample.md # fixture\n"
              scan root) ]

    let private logCases () =
        let format name old next = editRed name "MUT.format" old (fun () -> next)
        let change name old next = editRed name "MUT.single-change" old (fun () -> next)
        let mismatch name old next = editGreen name "MUT.header-mismatch" old next
        let size name extra = editRed name "MUT.size" failing (fun () -> failing + extra ())
        let multiTunit = tunit + " ; " + tunit
        let mixed = tunit + " ; " + command
        let mixedFailed =
            "failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n"
            + tunitFailed + failing + harnessFail
        let mixedPassed = "passed Method (1ms)\n" + tunitPassed + passing + harnessPass
        [ format "fail-format-sha" (sha + "\n") "123\n"
          format "fail-format-missing-command" "command: " "cmd: "
          format "fail-format-missing-mutation" "mutation: " "changed: "
          format "fail-format-missing-old" "- let" "old let"
          format "fail-format-missing-new" "+ let" "new let"
          format "fail-format-empty-command" ("command: " + command) "command: "
          format "fail-format-cr" failing ("\r\n" + failing)
          editGreen "fail-format-missing-restored" "MUT.format" "restored: " "changed: "
          evidence "fail-format-utf8" [ "MUT.format"; "MUT.red-not-failed" ] (fun root ->
              setup root doc None (Some greenLog)
              File.WriteAllBytes(Path.Combine(root, logPath "one" "red"), [| 255uy |])
              scan root)
          change "fail-single-change-same" "+ let one = 9" "+ let one = 1"
          change "fail-single-change-second-pair" failing ("- let two = 2\n+ let two = 4\n" + failing)
          rule "fail-single-change-two-specs" [ "MUT.single-change" ] doc
              (Some(redLog.Replace(spec, spec + " " + path + ":2")))
              (Some(greenLog.Replace(spec, spec + " " + path + ":2")))
          for name, invalid in [ "absolute", "/.harness/Fixture.fs:1"; "parent", ".harness/../Fixture.fs:1" ] do
              rule ("fail-single-change-" + name) [ "MUT.single-change" ]
                  (doc.Replace(spec, invalid)) (Some(redLog.Replace(spec, invalid))) (Some(greenLog.Replace(spec, invalid)))
          mismatch "fail-header-mismatch-sha" sha (String.replicate 40 "2")
          mismatch "fail-header-mismatch-command" command (command + " --filter case")
          mismatch "fail-header-mismatch-restored" spec (path + ":2")
          size "fail-size-line-limit" (fun () -> String.replicate 600 "\n")
          size "fail-size-byte-limit" (fun () -> String.replicate 65536 "x" + "\n")
          editRed "fail-red-not-failed-harness" "MUT.red-not-failed" failing (fun () -> "FAIL fixture.other\n")
          editGreen "fail-green-not-passed-harness" "MUT.green-not-passed" passing "PASS fixture.other\n"
          editRed "fail-red-contradictory" "MUT.red-not-failed" failing (fun () -> failing + passing)
          editRed "fail-red-indented" "MUT.red-not-failed" failing (fun () -> "FAIL fixture.other\n  \u001b[31m" + failing)
          editRed "fail-red-duplicate-status" "MUT.red-not-failed" failing (fun () -> failing + failing)
          editGreen "fail-green-indented-harness" "MUT.green-not-passed" passing ("  " + passing)
          tunitCase "fail-green-contradictory" [ "MUT.green-not-passed" ] "Ns.Class.Method"
              ("failed Method (1ms)\n" + tunitFailed)
              ("passed Method (1ms)\nfailed Method (1ms)\n" + tunitPassed)
          tunitCase "fail-green-indented-tunit" [ "MUT.green-not-passed" ] "Ns.Class.Method"
              ("failed Method (1ms)\n" + tunitFailed)
              ("  passed Method (1ms)\n" + tunitPassed)
          tunitCase "fail-red-indented-tunit" [ "MUT.red-not-failed" ] "Ns.Class.Method"
              ("  failed Method (1ms)\n" + tunitFailed)
              ("passed Method (1ms)\n" + tunitPassed)
          tunitCase "fail-green-skipped-and-passed" [ "MUT.green-not-passed" ] "Ns.Class.Method"
              ("failed Method (1ms)\n" + tunitFailed)
              ("passed Method (1ms)\nskipped Method (1ms)\n" + tunitPassed)
          tunitCase "fail-red-summary-zero" [ "MUT.red-not-failed" ] "Ns.Class.Method"
              ("failed Method (1ms)\n" + tunitSummary 0 1 1 0)
              ("passed Method (1ms)\n" + tunitPassed)
          tunitCase "fail-test-name-grammar" [ "MUT.test-name" ] "Method"
              ("failed Method (1ms)\n" + tunitFailed)
              ("passed Method (1ms)\n" + tunitPassed)
          rule "class-confirmed-by-stack-frame" []
              (head + table + row "one" spec "Ns.Class.Method" (link "one" "red") (link "one" "green") "red")
              (Some((red spec "let one = 1" "let one = 9"
                  "failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\nTest run summary: Failed!\n  total: 1\n  failed: 1\n  succeeded: 0\n  skipped: 0\n").Replace(command, "dotnet test tests/Example/ExampleTests.csproj -c Release -- --output detailed")))
              (Some((green spec "passed Method (1ms)\nTest run summary: Passed!\n  total: 1\n  failed: 0\n  succeeded: 1\n  skipped: 0\n").Replace(command, "dotnet test tests/Example/ExampleTests.csproj -c Release -- --output detailed")))
          tunitCase "exact-tunit-name-with-ansi" [] "Ns.Class.Method(a b)"
              ("\u001b[31mfailed Method(a b) (1.1m 2s)\u001b[0m\n" + tunitFailed)
              ("passed Method(a b) (3ms)\n" + tunitPassed)
          rule "fail-trim-anywhere" [ "MUT.size"; "MUT.size" ]
              (head + table + row "one" spec "Ns.Class.Method" (link "one" "red") (link "one" "green") "red")
              (Some((red spec "let one = 1" "let one = 9"
                  "failed Method (1ms)\n\u001b[31m[... 1 lines trimmed ...]\u001b[0m\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\nTest run summary: Failed!\n  total: 1\n  failed: 1\n  succeeded: 0\n  skipped: 0\n").Replace(command, tunit)))
              (Some((green spec "passed Method (1ms)\n[... 1 lines trimmed ...]\nTest run summary: Passed!\n  total: 1\n  failed: 0\n  succeeded: 1\n  skipped: 0\n").Replace(command, tunit)))
          tunitCase "fail-trim-anywhere-indented" [ "MUT.size" ] "Ns.Class.Method"
              ("failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n" + tunitFailed)
              "passed Method (1ms)\nTest run summary: Passed!\n  total: 1\n  failed: 0\n  succeeded: 1\n  skipped: 0\n  [... 1 lines trimmed ...]\n"
          tunitCase "fail-trim-anywhere-summary" [ "MUT.green-not-passed"; "MUT.size" ] "Ns.Class.Method"
              ("failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n" + tunitFailed)
              "passed Method (1ms)\nTest run summary: Failed!\n  total: 1\n[... 1 lines trimmed ...]\n  succeeded: 0\n  skipped: 0\n"
          rule "fail-trim-anywhere-header" [ "MUT.format"; "MUT.size" ] doc
              (Some(redLog.Replace("command: " + command, "[... 1 lines trimmed ...]"))) (Some greenLog)
          tunitCase "fail-missing-summary" [ "MUT.red-not-failed" ] "Ns.Class.Method"
              "failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n"
              ("passed Method (1ms)\n" + tunitPassed)
          tunitCase "fail-partial-summary" [ "MUT.green-not-passed" ] "Ns.Class.Method"
              ("failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n" + tunitFailed)
              "passed Method (1ms)\nTest run summary: Passed!\n  total: 1\n  failed: 0\n"
          editRed "fail-missing-selftest" "MUT.red-not-failed" harnessFail (fun () -> "")
          rule "fail-multirun-hidden-run" [ "MUT.green-not-passed" ]
              (head + table + row "one" spec "Ns.Class.Method" (link "one" "red") (link "one" "green") "red")
              (Some((red spec "let one = 1" "let one = 9"
                  ("failed Broken (1ms)\n  [Test Failure] broken\n    at Ns.Class.Broken() in C:\\src\\Fixture.cs:2\n"
                   + tunitFailed
                   + "failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n"
                   + tunitFailed)).Replace(command, multiTunit)))
              (Some((green spec ("passed Method (1ms)\n" + tunitPassed)).Replace(command, multiTunit)))
          tunitCase "fail-summary-count-mismatch" [ "MUT.red-not-failed" ] "Ns.Class.Method"
              ("failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n"
               + tunitFailed + tunitFailed)
              ("passed Method (1ms)\n" + tunitPassed)
          tunitCase "fail-duplicate-summary-field" [ "MUT.green-not-passed" ] "Ns.Class.Method"
              ("failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n" + tunitFailed)
              "passed Method (1ms)\nTest run summary: Passed!\n  total: 1\n  failed: 1\n  failed: 0\n  succeeded: 1\n  skipped: 0\n"
          rule "pass-multirun-complete" []
              (head + table + row "one" spec "Ns.Class.Method" (link "one" "red") (link "one" "green") "red")
              (Some((red spec "let one = 1" "let one = 9"
                  ("failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n"
                   + tunitFailed
                   + "failed Other (1ms)\n  [Test Failure] boom\n    at Ns.Class.Other() in C:\\src\\Fixture.cs:2\n"
                   + tunitFailed)).Replace(command, multiTunit)))
              (Some((green spec
                  ("passed Method (1ms)\n" + tunitPassed
                   + "passed Other (1ms)\n" + tunitPassed)).Replace(command, multiTunit)))
          rule "fail-selftest-count-mismatch" [ "MUT.red-not-failed" ] doc
              (Some(redLog.Replace(command, command + " ; " + command)))
              (Some((green spec (passingLog + harnessPass)).Replace(command, command + " ; " + command)))
          rule "fail-mixed-runner-missing-harness" [ "MUT.red-not-failed" ]
              (head + table + row "one" spec "Ns.Class.Method" (link "one" "red") (link "one" "green") "red")
              (Some((red spec "let one = 1" "let one = 9"
                  ("failed Method (1ms)\n  [Test Failure] boom\n    at Ns.Class.Method() in C:\\src\\Fixture.cs:1\n"
                   + tunitFailed)).Replace(command, mixed)))
              (Some((green spec mixedPassed).Replace(command, mixed)))
          rule "fail-mixed-runner-missing-tunit" [ "MUT.green-not-passed" ]
              (head + table + row "one" spec "harness:fixture.case" (link "one" "red") (link "one" "green") "red")
              (Some((red spec "let one = 1" "let one = 9" mixedFailed).Replace(command, mixed)))
              (Some((green spec (passing + harnessPass)).Replace(command, mixed)))
          rule "pass-mixed-runner-complete" []
              (head + table + row "one" spec "Ns.Class.Method" (link "one" "red") (link "one" "green") "red")
              (Some((red spec "let one = 1" "let one = 9" mixedFailed).Replace(command, mixed)))
              (Some((green spec mixedPassed).Replace(command, mixed))) ]

    let private pair root first second annotate sameMutation =
        let secondSpec = if sameMutation then spec else path + ":2"
        let result next = if annotate then "red; shared-signature: " + next else "red"
        let proof id coordinate next = row id coordinate "harness:fixture.case" (link id "red") (link id "green") (result next)
        setup root (head + table + proof "one" spec "two" + proof "two" secondSpec "one")
            (Some(red spec "let one = 1" "let one = 9" first)) (Some greenLog)
        write root (logPath "two" "red") (red secondSpec (if sameMutation then "let one = 1" else "let two = 2") "let replacement = 8" second)
        write root (logPath "two" "green") (green secondSpec passingLog)

    let private signatureCases () =
        let duplicate = [ "MUT.duplicate-output"; "MUT.duplicate-output" ]
        let check name expected first second annotated sameMutation =
            evidence name expected (fun root -> pair root first second annotated sameMutation; scan root)
        let customPair name expected first second resultOne resultTwo oldOne oldTwo sourceText =
            evidence name expected (fun root ->
                write root path sourceText
                write root markdown
                    (head + table
                     + row "one" spec "harness:fixture.case" (link "one" "red") (link "one" "green") resultOne
                     + row "two" (path + ":2") "harness:fixture.case" (link "two" "red") (link "two" "green") resultTwo)
                write root (logPath "one" "red") (red spec oldOne "let one = 9" first)
                write root (logPath "one" "green") (green spec passingLog)
                write root (logPath "two" "red") (red (path + ":2") oldTwo "let replacement = 8" second)
                write root (logPath "two" "green") (green (path + ":2") passingLog)
                scan root)
        let groupOther = "FAIL fixture.other\nexpected 3\nFAIL fixture.third\nexpected 4\n"
        let groupFirst = failing + "expected 2\n"
        let withAssertion s = failing + s + "\n  at Fixture.Run() in src/Fixture.fs:9\n"
        let groupFirstLog = groupFirst + harnessFail
        let bothGroups = groupFirst + groupOther + harnessFail
        let withAssertionLog s = withAssertion s + harnessFail
        [ check "distinct-assertions" [] (withAssertionLog "at Assert.That(one)") (withAssertionLog "at Assert.That(two)") false false
          check "distinct-paths" [] (withAssertionLog "expected fake.com") (withAssertionLog "expected fake.cmd::$DATA") false false
          check "fail-duplicate-output-reordered" duplicate bothGroups (groupOther + groupFirst + harnessFail) false false
          check "fail-shared-signature-group" duplicate bothGroups bothGroups true false
          check "fail-shared-signature-same-mutation" duplicate groupFirstLog groupFirstLog true true
          check "fail-duplicate-output-guids" duplicate
              (withAssertionLog "temp/236db789-44aa-42a2-a8e2-0c79527bcfb6")
              (withAssertionLog "temp/baa45a7c-bb77-42c9-ac1b-e785cc5ddb01") false false
          check "fail-duplicate-output-hex" duplicate
              (withAssertionLog ("value " + String.replicate 32 "b")) (withAssertionLog ("value " + String.replicate 32 "e")) false false
          check "fail-duplicate-output-durations" duplicate
              (withAssertionLog "expected a (1.2m 3s) [4s]") (withAssertionLog "expected a (1s 2.3ms) [1.2s]") false false
          check "fail-duplicate-output-stack" duplicate
              (withAssertionLog "expected a") (failing + "expected a\n  at Other.Run() in src/Other.fs:10\n" + harnessFail) false false
          check "fail-duplicate-output-from" duplicate
              (failing + "expected a\n  from here\nleft\n" + harnessFail)
              (failing + "expected a\n  from there\nright\n" + harnessFail) false false
          customPair "fail-shared-signature-self" duplicate groupFirstLog groupFirstLog
              "red; shared-signature: one" "red; shared-signature: two" "let one = 1" "let two = 2" source
          customPair "fail-shared-signature-unknown" duplicate groupFirstLog groupFirstLog
              "red; shared-signature: three" "red; shared-signature: one" "let one = 1" "let two = 2" source
          evidence "fail-shared-signature-cross-file" duplicate (fun root ->
              write root path source
              write root markdown
                  (head + table
                   + row "one" spec "harness:fixture.case" (link "one" "red") (link "one" "green") "red; shared-signature: two")
              write root "docs/evidence/other.md"
                  (head + table
                   + row "two" (path + ":2") "harness:fixture.case" "[red](other/mutations/two.red.txt)" "[green](other/mutations/two.green.txt)" "red; shared-signature: one")
              write root (logPath "one" "red") (red spec "let one = 1" "let one = 9" groupFirstLog)
              write root (logPath "one" "green") (green spec passingLog)
              write root "docs/evidence/other/mutations/two.red.txt" (red (path + ":2") "let two = 2" "let replacement = 8" groupFirstLog)
              write root "docs/evidence/other/mutations/two.green.txt" (green (path + ":2") passingLog)
              scan root)
          evidence "fail-shared-signature-other-rule"
              [ "MUT.duplicate-output"; "MUT.duplicate-output"; "MUT.green-not-passed" ] (fun root ->
              write root path source
              write root markdown
                  (head + table
                   + row "one" spec "harness:fixture.case" (link "one" "red") (link "one" "green") "red; shared-signature: two"
                   + row "two" (path + ":2") "harness:fixture.case" (link "two" "red") (link "two" "green") "red; shared-signature: one")
              write root (logPath "one" "red") (red spec "let one = 1" "let one = 9" failingLog)
              write root (logPath "one" "green") (green spec passingLog)
              write root (logPath "two" "red") (red (path + ":2") "let two = 2" "let replacement = 8" failingLog)
              write root (logPath "two" "green") (green (path + ":2") ("PASS fixture.other\n" + harnessPass))
              scan root)
          evidence "fail-shared-signature-multi-cite" duplicate (fun root ->
              write root path source
              write root markdown
                  (head + table
                   + row "one" spec "harness:fixture.case; harness:fixture.case" (link "one" "red") (link "one" "green") "red; shared-signature: two"
                   + row "two" (path + ":2") "harness:fixture.case; harness:fixture.case" (link "two" "red") (link "two" "green") "red; shared-signature: one")
              write root (logPath "one" "red") (red spec "let one = 1" "let one = 9" failingLog)
              write root (logPath "one" "green") (green spec passingLog)
              write root (logPath "two" "red") (red (path + ":2") "let two = 2" "let replacement = 8" failingLog)
              write root (logPath "two" "green") (green (path + ":2") passingLog)
              scan root)
          evidence "fail-shared-signature-same-change" duplicate (fun root ->
              write root path "let one = 1\nlet one = 1\n"
              write root markdown
                  (head + table
                   + row "one" spec "harness:fixture.case" (link "one" "red") (link "one" "green") "red; shared-signature: two"
                   + row "two" (path + ":2") "harness:fixture.case" (link "two" "red") (link "two" "green") "red; shared-signature: one")
              write root (logPath "one" "red") (red spec "let one = 1" "let one = 9" groupFirstLog)
              write root (logPath "one" "green") (green spec passingLog)
              write root (logPath "two" "red") (red (path + ":2") "let one = 1" "let one = 9" groupFirstLog)
              write root (logPath "two" "green") (green (path + ":2") passingLog)
              scan root)
          evidence "fail-shared-signature-tunit-summary" duplicate (fun root ->
              let redOut = "failed Method (1ms)\nTest run summary: Failed!\n  total: 1\n  failed: 2\n  succeeded: 0\n  skipped: 0\n"
              let greenOut = "passed Method (1ms)\nTest run summary: Passed!\n  total: 1\n  failed: 0\n  succeeded: 1\n  skipped: 0\n"
              write root path source
              write root markdown
                  (head + table
                   + row "one" spec "Ns.Class.Method" (link "one" "red") (link "one" "green") "red; shared-signature: two"
                   + row "two" (path + ":2") "Ns.Class.Method" (link "two" "red") (link "two" "green") "red; shared-signature: one")
              write root (logPath "one" "red") ((red spec "let one = 1" "let one = 9" redOut).Replace(command, tunit))
              write root (logPath "one" "green") ((green spec greenOut).Replace(command, tunit))
              write root (logPath "two" "red") ((red (path + ":2") "let two = 2" "let replacement = 8" redOut).Replace(command, tunit))
              write root (logPath "two" "green") ((green (path + ":2") greenOut).Replace(command, tunit))
              scan root)
          "evidence-guard.shared-signature", [], lazy (
              temporary (fun root ->
                  pair root groupFirstLog groupFirstLog true false
                  let rules = scan root
                  let entries = (EvidenceGuard.summary root).Split("; ") |> Array.filter (fun value -> value.StartsWith("INFO shared-signature "))
                  rules = [] && entries = [| "INFO shared-signature one, two" |], sprintf "rules %A; INFO %A" rules entries)) ]

    let private legacyCases () =
        let tryEntry name expected entry atBase title atHead =
            evidence name expected (fun root ->
                init root
                write root legacy atBase
                if atHead = "" then write root ("docs/evidence/" + entry) "# legacy\n"
                let baseCommit = commit root title
                if atHead <> "" then write root ("docs/evidence/" + entry) atHead
                write root legacy (entry + (if name = "fail-legacy-entry" then "" else " # fixture") + "\n")
                Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
                scan root)
        let bootstrapLegacyWith name expected include0004 reasonFor change =
            evidence name expected (fun root ->
                let historical =
                    [ "0001-walking-skeleton.md", "0001"
                      "0002-harness-completion.md", "0002"
                      "0003-github-auth-token-lifecycle.md", "0003"
                      "0019-m365-broker-chain-winrt.md", "0019"
                      "0002b-test-egress-guard.md", "0002b" ]
                let all =
                    if include0004 then historical @ [ ("0004-config-catalog-operator-routes.md", "0004") ]
                    else historical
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
                let rows =
                    all |> List.map (fun (filename, id) ->
                        sprintf "| [%s](../goals/%s) | Done |" id filename)
                write root "docs/design.md" ("| Goal | Status |\n|---|---|\n" + String.concat "\n" rows + "\n")
                let basis = commit root "chore: bootstrap base"
                let entries = (List.map fst all @ [ "m365-auth-aot-spike.md" ]) |> change
                write root legacy
                    (entries |> List.map (fun filename -> filename + " # " + reasonFor filename + "\n") |> String.concat "")
                Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", basis)
                scan root)
        let bootstrapLegacy name expected change =
            bootstrapLegacyWith name expected false (fun _ -> "fixture") change
        [ tryEntry "fail-legacy-entry" [ "MUT.legacy-entry" ] "sample.md" "sample.md # fixture\n" "chore: base" ""
          tryEntry "fail-legacy-entry-new-file" [ "MUT.legacy-entry" ] "sample.md" "sample.md # fixture\n" "chore: base" "# on the branch\n"
          tryEntry "fail-legacy-entry-unmerged-goal" [ "MUT.legacy-entry" ] "0042-x.md" "0042-x.md # fixture\n" "chore: base" ""
          tryEntry "fail-legacy-entry-appended" [ "MUT.legacy-entry" ] "0042-x.md" "# closed\n" "feat: Goal 0042 fixture (#9)" ""
          tryEntry "legacy-admitted" [] "0042-x.md" "0042-x.md # fixture\n" "feat: Goal 0042 fixture (#9)" ""
          evidence "legacy-removal" [] (fun root ->
              init root
              write root legacy "sample.md # fixture\n"
              write root "docs/evidence/sample.md" "# Legacy\n"
              let baseCommit = commit root "chore: base"
              write root legacy "# removed\n"
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
              scan root)
          evidence "legacy-excluded-from-log-scans" [] (fun root ->
              write root legacy "legacy.md # fixture\n"
              write root "docs/evidence/legacy.md"
                  "# Legacy\n\n| Id | Mutation | Test | Red log | Green log | Result (pre-0002c) |\n|---|---|---|---|---|---|\n| `x` | old | `harness:x` | [red](legacy/mutations/dup.red.txt) | not run | red |\n"
              write root "docs/evidence/legacy/mutations/dup.red.txt" (red spec "let one = 1" "let one = 9" failing)
              write root "docs/evidence/legacy/mutations/dup2.red.txt" (red spec "let one = 1" "let one = 9" failing)
              write root "docs/evidence/legacy/mutations/orphan.red.txt" "orphan\n"
              scan root)
          evidence "legacy-unresolved-existing" [] (fun root ->
              write root legacy "0042-x.md # fixture\n"
              write root "docs/evidence/0042-x.md" "# Legacy\n"
              scan root)
          evidence "fail-legacy-unresolved-missing" [ "MUT.legacy-entry" ] (fun root ->
              write root legacy "0042-x.md # fixture\n"
              scan root)
          bootstrapLegacy "legacy-bootstrap" [] id
          bootstrapLegacy "fail-legacy-bootstrap-extra" [ "MUT.legacy-entry" ] (fun entries -> "extra.md" :: entries)
          bootstrapLegacy "fail-legacy-bootstrap-missing" [ "MUT.legacy-entry" ] List.tail
          bootstrapLegacyWith "legacy-bootstrap-0004-fallback" [] true
              (fun name -> if name = "0004-config-catalog-operator-routes.md" then "merged; rejected: MUT.format" else "fixture") id
          bootstrapLegacyWith "fail-legacy-bootstrap-0004-reason" [ "MUT.legacy-entry" ] true (fun _ -> "fixture") id
          evidence "lowercase-goal-not-merged" [] (fun root ->
              write root legacy "# closed\n"
              write root "goals/0042-x.md" "# Fixture goal\n\nStatus: Ready\n"
              write root "docs/design.md" "# design\n\n| Goal | Status |\n|---|---|\n| [0042](../goals/0042-x.md) | Ready |\n"
              init root
              let head = commit root "feat: goal 0042 x (#9)"
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", head)
              scan root)
          evidence "fail-lifecycle-case" [ "MUT.lifecycle" ] (fun root ->
              write root "goals/0042-x.md" "# Fixture goal\n\nStatus: done (note)\n"
              scan root)
          evidence "fail-lifecycle-table-case" [ "MUT.lifecycle" ] (fun root ->
              write root "goals/0042-x.md" "# Fixture goal\n\nStatus: Ready\n"
              write root "docs/design.md" "| Goal | Status |\n|---|---|\n| [42](../goals/0042-x.md) | done |\n"
              scan root)
          evidence "fail-base-unrelated-history" [ "MUT.base-unresolved" ] (fun root ->
              init root
              write root "README.md" "base\n"
              let baseCommit = commit root "chore: base"
              git root [ "switch"; "--orphan"; "unrelated" ] |> ignore
              write root "README.md" "unrelated\n"
              commit root "chore: unrelated" |> ignore
              Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", baseCommit)
              scan root) ]

    let private workflowCases root =
        let path = ".github/workflows/ci.yml"
        let fixture = lazy (File.ReadAllText(Path.Combine(root, ".harness/fixtures/workflow-guard/pass", path)).Replace("\r\n", "\n"))
        let check name (before: string) (after: string) =
            "workflow-guard." + name, [ "WF.guards-full-history" ], lazy (
                temporary (fun tree ->
                    write tree path (fixture.Value.Replace(before, after))
                    let pin = ".harness/dotnet10-sdk.txt"
                    write tree pin (File.ReadAllText(Path.Combine(root, ".harness/fixtures/workflow-guard/pass", pin)))
                    let rules = WorkflowGuard.scan tree |> List.map (fun item -> item.Rule)
                    rules = [ "WF.guards-full-history" ], sprintf "%A" rules))
        [ check "fail-evidence-base-split" "origin/main\" >> \"$GITHUB_ENV\"\n          fi"
              "fallback\" >> \"$GITHUB_ENV\"\n          fi\n      - run: echo origin/main"
          check "fail-evidence-base-interpolated" "\"$REF\"" "\"${{ github.ref }}\"" ]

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
                baseInfo.BaseCommit = Some first && baseInfo.MergeBase = Some first && baseInfo.Source = "env" && not baseInfo.Unresolved,
                sprintf "base=%A" baseInfo))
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
                baseInfo.BaseCommit = Some second && baseInfo.MergeBase = Some second && baseInfo.Source = "env" && not baseInfo.Unresolved,
                sprintf "base=%A" baseInfo))
          "evidence-base.unset-warn", [], lazy (
            temporary (fun root ->
                write root "README.md" "fixture\n"
                init root
                commit root "chore: trunk" |> ignore
                git root [ "branch"; "-M"; "trunk" ] |> ignore
                let baseInfo = EvidenceLifecycle.resolveBase root
                let frozen, _ = EvidenceLifecycle.frozenFor root baseInfo
                let summary = EvidenceGuard.summary root
                let rules = scan root
                baseInfo.Unresolved && baseInfo.MergeBase.IsNone && frozen.IsEmpty
                && summary.Contains("WARN evidence base unresolved; nothing frozen", StringComparison.Ordinal)
                && rules.IsEmpty, summary)) ]

    let cases root =
        rowCases () @ logCases () @ signatureCases () @ legacyCases () @ workflowCases root @ evidenceBaseCases ()

    let provesPass name =
        List.contains name
            [ "evidence-guard.canonical-link"; "evidence-guard.distinct-assertions"
              "evidence-guard.shared-signature"; "evidence-guard.legacy-admitted"
              "evidence-guard.pass-multirun-complete"; "evidence-guard.pass-mixed-runner-complete" ]
