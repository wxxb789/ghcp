namespace Ghcp.Harness

module SelfTestMore =

    open System
    open System.IO
    open System.Net.Http
    open System.Net.ServerSentEvents
    open System.Text
    open System.Text.Json
    open System.Xml.Linq

    let private fixture (root: string) (guard: string) (caseName: string) : string =
        Path.Combine(root, ".harness", "fixtures", guard, caseName)

    let private rules (root: string) (guard: string) (caseName: string) : string list =
        GuardRegistry.scanTree (fixture root guard caseName) guard
        |> List.map (fun finding -> finding.Rule)

    let private expectRule (root: string) (name: string) (guard: string) (caseName: string) (rule: string) =
        let found = rules root guard caseName
        name, List.contains rule found, String.Join(", ", found |> List.distinct)

    let private expectPass (root: string) (name: string) (guard: string) (caseName: string) =
        let found = rules root guard caseName
        name, found.IsEmpty, String.Join(", ", found |> List.distinct)

    let private expectBothWarningChecks root name caseName =
        let findings = GuardRegistry.scanTree (fixture root "lockfile-guard" caseName) "lockfile-guard"
        let warningLines = findings |> List.choose (fun finding -> if finding.Rule = "LOCK.il-nowarn" then Some finding.Line else None)
        name, (List.contains 0 warningLines && List.exists ((<) 0) warningLines), sprintf "raw/evaluated warning lines: %A" warningLines

    let private egressExpected =
        [ "Inherited", "EGRESS.detector-missing"
          "Conditional", "EGRESS.detector-missing"
          "Partial", "EGRESS.detector-missing"
          "NoOutput", "EGRESS.detector-missing"
          "Malformed", "SCAN.host" ]

    let private egressName project = "egress-guard.evaluated." + project
    let private egressValidName = egressName "valid-forms"

    let private egressCases root =
        let detected = lazy (
            // This fixture conditions on Configuration and project name, not RID. The separate
            // real-rid-neutral-clean case still exercises all cells, including a RID condition.
            EgressGuard.scanMatrix (fixture root "egress-guard" "evaluated-items") [ "Debug", ""; "Release", "" ]
            |> List.map (fun (finding: EgressGuard.EgressFinding) -> finding.Rule, finding.Path) |> Set.ofList)
        let expected project rule = rule, sprintf "tests/%s/%s.csproj" project project
        [ for project, rule in egressExpected do
              yield egressName project, [ rule ], lazy (detected.Value.Contains(expected project rule), sprintf "%A" detected.Value)
          yield egressValidName, [], lazy (
              detected.Value = (egressExpected |> List.map (fun (project, rule) -> expected project rule) |> Set.ofList),
              sprintf "%A" detected.Value) ]

    let private lineName = "linetext.crlf"
    let private pathName = "pathtext.windows-separator"
    let private squashName = "scrape.squash-title-exact-id"
    let private multilineName = "lockfile-guard.fail-nowarn-multiline"
    let private secretName = "secret-log-guard.fail-acronym-token"
    let private trustName = "trust-guard.fail-banned-name-literal"

    let private jsonLeaf (literal: string) =
        use document = JsonDocument.Parse literal
        ParsedText.ofJsonString document.RootElement

    let private truncateCase () =
        let first = jsonLeaf "\"one whole line\""
        let lines = [ first; jsonLeaf "\"another line\"" ]
        Display.truncate 1 lines = [ first ] && Display.truncate 0 lines = [], "truncate keeps only whole lines"

    let private suffixCase () =
        Identifier.hasSuffix "AccessTokens" "tokens"
        && not (Identifier.hasSuffix "AccessTokensCount" "tokens")
        && not (Identifier.hasSuffix "Microprompts" "prompts"), "suffix must be the final identifier word"

    let private equalsCase () =
        let exact = jsonLeaf "\"one\""
        let differentCase = jsonLeaf "\"One\""
        ParsedText.equals (exact, RuleTable.one)
        && not (ParsedText.equals (differentCase, RuleTable.one))
        && not (ParsedText.equals (jsonLeaf "\"one more\"", RuleTable.one))
        && ParsedText.equals (differentCase, RuleTable.one, StringComparison.OrdinalIgnoreCase), "equality is exact and ordinal by default"

    let private startsWithCase () =
        let differentCase = jsonLeaf "\"isWindows\""
        ParsedText.startsWith (jsonLeaf "\"IsWindows\"", RuleTable.is)
        && not (ParsedText.startsWith (jsonLeaf "\"ThisIsWindows\"", RuleTable.is))
        && not (ParsedText.startsWith (differentCase, RuleTable.is))
        && ParsedText.startsWith (differentCase, RuleTable.is, StringComparison.OrdinalIgnoreCase), "prefix must begin at the first character"

    let private jsonStringCase () =
        use document = JsonDocument.Parse """{"two":"o\u006ee"}"""
        let property = document.RootElement.EnumerateObject() |> Seq.exactlyOne
        ParsedText.equals (ParsedText.ofJsonString property.Value, RuleTable.one)
        && ParsedText.equals (ParsedText.ofJsonString property, RuleTable.two), "JSON string decodes the value; property producer preserves the name"

    let private xmlValueCase () =
        let element = XElement.Parse "<root sample='t&#119;o'>o&#110;e</root>"
        ParsedText.equals (ParsedText.ofXmlValue element, RuleTable.one)
        && ParsedText.equals (ParsedText.ofXmlValue (element.Attribute(XName.Get "sample")), RuleTable.two), "XML element and attribute preserve decoded text"

    let private uriComponentCase () =
        let uri = Uri "https://example.invalid/two?ignore=other#one%20two"
        ParsedText.ofUriComponent uri UriComponents.Fragment = jsonLeaf "\"one%20two\"", "URI component preserves escaping without the fragment delimiter"

    let private sseDataCase () =
        use stream = new MemoryStream(Encoding.UTF8.GetBytes "event: update\ndata: one\ndata: two\n\n")
        let item = SseParser.Create(stream).Enumerate() |> Seq.exactlyOne
        ParsedText.ofSseData item = jsonLeaf "\"one\\ntwo\"", "SSE producer keeps data lines, not the event name"

    let private headerValueCase () =
        use response = new HttpResponseMessage()
        response.Headers.Add("X-Fixture", [ "one"; "two" ])
        ParsedText.ofHeaderValue response.Headers "X-Fixture" = jsonLeaf "\"one, two\""
        && ParsedText.ofHeaderValue response.Headers "X-Missing" = jsonLeaf "\"\"", "header values are joined in order; missing header is empty"

    let private ruleTextCase () =
        let one = jsonLeaf "\"one\""
        ParsedText.equals (one, RuleTable.one) && not (ParsedText.equals (one, RuleTable.two)), "rule table preserves distinct lexical values"

    let private secretValueCase () =
        let planted = SecretValue.ofPlantedFixture "planted-fixture-only"
        ParsedText.equals (jsonLeaf "\"planted-fixture-only\"", planted)
        && not (ParsedText.equals (jsonLeaf "\"other-fixture\"", planted)), "fixture secret preserves its value and rejects a different one"

    let private leafCases =
        [ "prim.display-truncate", truncateCase
          "prim.identifier-has-suffix", suffixCase
          "prim.parsedtext-equals", equalsCase
          "prim.parsedtext-starts-with", startsWithCase
          "prim.of-json-string", jsonStringCase
          "prim.of-xml-value", xmlValueCase
          "prim.of-uri-component", uriComponentCase
          "prim.of-sse-data", sseDataCase
          "prim.of-header-value", headerValueCase
          "prim.ruletext-of-rule-table", ruleTextCase
          "prim.secretvalue-of-planted-fixture", secretValueCase ]

    let private syntaxValueName = "prim.of-syntax-value-text"
    let private unsafeWrapName = "prim.unsafe-wrap"
    let private capturedLineName = "prim.of-captured-line"

    let primitiveCaseNames =
        [ lineName; pathName; squashName; multilineName; secretName; trustName; syntaxValueName; unsafeWrapName; capturedLineName ]
        @ List.map fst leafCases

    let private lineCase () =
        [ lineName, [], lazy (
              let capture = ProcCapture.create 0 "one\r\ntwo\n" "" false false
              let lines = LineText.lines capture
              (match lines with
               | [ first; second ] ->
                   let oneLine = LineText.single (ProcCapture.create 0 "one\r\n" "" false false)
                   ParsedText.equals (first, RuleTable.one)
                   && ParsedText.equals (second, RuleTable.two)
                   && ParsedText.equals (oneLine, RuleTable.one)
               | _ -> false),
              sprintf "%d line(s)" lines.Length)
          capturedLineName, [], lazy (
              let capture = ProcCapture.create 0 "one\r\n\r\ntwo\n" "not stdout\n" false false
              let lines = ParsedText.ofCapturedLine capture
              lines = [ jsonLeaf "\"one\""; jsonLeaf "\"\""; jsonLeaf "\"two\"" ],
              sprintf "captured %d line(s); expected the interior blank, not the trailing delimiter or stderr" lines.Length) ]

    let private primitiveCases () =
        let parse index read =
            use document = JsonDocument.Parse("[\"fix: Goal 0002d-1 wrong (#9)\",\"fix: Goal 0002d right (#9)\"]")
            read (ParsedText.ofJsonString document.RootElement.[index])

        [ (squashName, lazy (
              let wrongId = parse 0 (SquashTitle.parse [ "0002d" ])
              let rightId = parse 1 (SquashTitle.parse [ "0002d" ])
              wrongId.IsNone && rightId = Some "0002d", sprintf "wrong=%A right=%A" wrongId rightId)) ]
        @ [ "squash-title.rejects-hyphen-suffix", lazy (
                let wrongId = parse 0 (SquashTitle.parse [ "0002d" ])
                wrongId.IsNone, sprintf "parsed=%A" wrongId)
            "squash-title.accepts-letter-suffix", lazy (
                let goalIds = [ "0002d"; "0019a" ]
                use document = JsonDocument.Parse("[\"feat: Goal 0019a M365 broker (#13)\"]")
                let parsed = SquashTitle.parse goalIds (ParsedText.ofJsonString document.RootElement.[0])
                parsed = Some "0019a", sprintf "parsed=%A" parsed) ]

    let private evidenceStatusPunctuation () =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-goal-status-")
        let stem = "0041-status"
        let goal = "goals/" + stem + ".md"
        let design = "docs/design.md"
        try
            Directory.CreateDirectory(Path.Combine(directory.FullName, "goals")) |> ignore
            Directory.CreateDirectory(Path.Combine(directory.FullName, "docs")) |> ignore
            let check fileStatus tableStatus frozen =
                File.WriteAllText(Path.Combine(directory.FullName, goal), "# Status\n\nStatus: " + fileStatus + "\n")
                File.WriteAllText(
                    Path.Combine(directory.FullName, design),
                    sprintf "| Goal | Status |\n|---|---|\n| [%s](../%s) | %s |\n" stem goal tableStatus
                )
                let tableRows, entries =
                    match EvidenceResults.readMarkdown directory.FullName [ goal; design ] with
                    | Ok files ->
                        let rows =
                            match files.TryFind design with
                            | Some file -> EvidenceLifecycle.goalTableRowsFromMarkdown file
                            | None -> []
                        rows, EvidenceLifecycle.goalEntriesFrom files [ goal ]
                    | Error _ -> [], []
                EvidenceLifecycle.lifecycleFindings directory.FullName tableRows entries frozen []
                |> List.map (fun f -> f.Rule, f.Path, f.Message)
            let doneWithNotes = check "Done (file note)" "Done (table note)" [ stem ]
            let badFile = check "Done, file note" "Done" [ stem ]
            let badTable = check "Done" "Done, table note" [ stem ]
            let onlyBadStatus = check "Ready" "Done, table note" []
            let markdownInline = check "Ready" "Done*" []
            let markdownEntity = check "Ready" "Done&amp;" []
            let markdownCode = check "Ready" "Done`x`" []
            let markdownEscape = check "Ready" "Done\\!" []
            let invalidTable word = "MUT.lifecycle", "docs/design.md", sprintf "goal 0041-status has unrecognized goal-table status '%s'" word
            let mismatch tableDone fileDone =
                "MUT.lifecycle", "docs/design.md", sprintf "goal 0041-status disagrees: goal-table Done=%b, goal-file Done=%b, frozen=true" tableDone fileDone
            (doneWithNotes.IsEmpty
             && badFile = [ ("MUT.lifecycle", goal, "unrecognized goal status 'Done,'"); mismatch true false ]
             && badTable = [ invalidTable "Done,"; mismatch false true ]
             && onlyBadStatus = [ invalidTable "Done," ]
             && markdownInline = [ invalidTable "Done*" ]
             && markdownEntity = [ invalidTable "Done&amp;" ]
             && markdownCode = [ invalidTable "Done`x`" ]
             && markdownEscape = [ invalidTable "Done\\!" ]),
            sprintf "valid=%A, file=%A, table=%A, non-frozen=%A, inline=%A, entity=%A, code=%A, escape=%A"
                doneWithNotes badFile badTable onlyBadStatus markdownInline markdownEntity markdownCode markdownEscape
        finally
            directory.Delete(true)

    let private unrestoredCase root =
        let path = "src/Ghcp/Ghcp.csproj"
        let tree = fixture root "lockfile-guard" "fail-clean-unrestored"
        let clean = not (File.Exists(Path.Combine(tree, "src/Ghcp/obj/project.assets.json")))
        let evaluation = AnalyzerHostSupport.evaluateMsBuildWithoutRestore tree path [] [ "NoWarn"; "WarningsNotAsErrors" ] []
        let findings = GuardRegistry.scanTree tree "lockfile-guard"
        let rules = findings |> List.choose (fun finding -> if finding.Path = path then Some finding.Rule else None)
        (clean && Result.isOk evaluation && List.contains "LOCK.unrestored" rules && List.contains "SCAN.restore" rules),
        sprintf "clean=%b evaluable without restore=%b findings=%A" clean (Result.isOk evaluation) rules

    let private publishedLaunchCase root =
        let suffix = if OperatingSystem.IsWindows() then ".exe" else ""
        let file = "ghcp" + suffix
        let valid = Path.Combine(root, "artifacts", "publish", "win-x64", file)
        let tool = Path.Combine(root, "artifacts", "publish-tools", "win-x64", "ghcp-mock", "ghcp-mock" + suffix)
        let reject path =
            try Proc.publishedExecutable root path |> ignore; false
            with :? ArgumentException -> true

        let passed =
            Proc.publishedExecutable root valid = valid
            && Proc.publishedExecutable root tool = tool
            && reject (Path.Combine(root, "elsewhere", "win-x64", file))
            && reject (Path.Combine(root, "artifacts", "publish", "win-x64", "git"))
            && reject (Path.Combine(root, "artifacts", "publish", "arbitrary", file))

        passed, "only the published ghcp executable under a supported RID is allowed"

    let private cleanRidNeutralEgress root =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-egress-")
        try
            let path = "tests/Bypass/Bypass.csproj"
            File.Copy(Path.Combine(root, "global.json"), Path.Combine(directory.FullName, "global.json"))
            File.WriteAllText(Path.Combine(directory.FullName, Repo.SolutionFileName), "<Solution />")
            let project = Path.Combine(directory.FullName, path)
            Directory.CreateDirectory(Path.GetDirectoryName project) |> ignore
            File.WriteAllText(project, """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><RestorePackagesWithLockFile>true</RestorePackagesWithLockFile></PropertyGroup>
  <ItemGroup Condition="'$(RuntimeIdentifier)' == ''"><PackageReference Include='TUnit' Version='1.0.0' /></ItemGroup>
</Project>""")
            let findings = EgressGuard.scan directory.FullName
            let noRestore = not (Directory.Exists(Path.Combine(directory.FullName, "tests/Bypass/obj")))
            List.map (fun (finding: EgressGuard.EgressFinding) -> finding.Rule, finding.Path) findings = [ ("EGRESS.detector-missing", path) ]
            && noRestore, sprintf "no restore=%b; %A" noRestore findings
        finally
            directory.Delete(true)

    let private mechanicalTree (thresholds: bool) (goalProof: bool) =
        let directory = Directory.CreateTempSubdirectory("ghcp-evidence-mechanical-")
        let root = directory.FullName
        let previousBase = Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        let previousMutation = Environment.GetEnvironmentVariable "GHCP_MUTATION_EVIDENCE_BASE"
        let setBase value = Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", value)
        let setMutation value = Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", value)
        try
            setBase null
            setMutation null
            SelfTestEvidence.write root "README.md" "fixture\n"
            SelfTestEvidence.write root ".harness/evidence-legacy.json" """{"schema":1,"entries":[]}"""
            SelfTestEvidence.init root
            let baseCommit = SelfTestEvidence.commit root "chore: base"
            SelfTestEvidence.write root ".harness/Fixture.fs" "let value = 1\n"
            let proofText = if goalProof then "Base-red must-fail test fails before the fix." else "The result is checked."
            let baseRedSection = if goalProof then "## Base-red proof\n\n- must-fail.\n\n" else ""
            SelfTestEvidence.write root "goals/0099-fresh-goal.md"
                ("# 0099 fresh\n\nStatus: Ready\n\n## Verification and mechanical Done-when\n\n" + proofText + "\n")
            SelfTestEvidence.write root "docs/design.md" "| Goal | Status |\n|---|---|\n| [0099](../goals/0099-fresh-goal.md) | Ready |\n"
            SelfTestEvidence.write root "docs/evidence/0099-fresh-goal.md"
                ("# 0099 evidence\n\n## Done when\n\n- mechanical threshold.\n\n" + baseRedSection
                 + "## Mutation proofs\n\n| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n| p001 | `.harness/Fixture.fs:1` changes the value | `Ghcp.CodecTests.FreshTests.MustFail` | [red](0099-fresh-goal/mutations/p001.red.trx) | [green](0099-fresh-goal/mutations/p001.green.trx) | red |\n")
            SelfTestEvidence.write root "docs/evidence/0099-fresh-goal/probes/parse-mutation-plan.ts" "// fixture probe\n"
            if thresholds then
                SelfTestEvidence.write root "docs/evidence/0099-fresh-goal/count-thresholds.json"
                    """[{"class":"FreshTests","project":"Ghcp.CodecTests","threshold":1}]"""
            let scan () = EvidenceGuard.scan root |> List.map _.Rule
            setBase baseCommit
            let before = scan ()
            SelfTestEvidence.write root ".harness/evidence-frozen.txt" "0099-fresh-goal\n"
            SelfTestEvidence.write root "goals/0099-fresh-goal.md"
                ("# 0099 fresh\n\nStatus: Done\n\n## Verification and mechanical Done-when\n\n" + proofText + "\n")
            SelfTestEvidence.write root "docs/design.md" "| Goal | Status |\n|---|---|\n| [0099](../goals/0099-fresh-goal.md) | Done |\n"
            SelfTestEvidence.commit root "feat: Goal 0099 fresh goal (#1)" |> ignore
            setMutation "HEAD"
            let afterFreeze = scan ()
            before, afterFreeze
        finally
            setBase previousBase
            setMutation previousMutation
            for file in directory.EnumerateFiles("*", SearchOption.AllDirectories) do
                if file.IsReadOnly then file.IsReadOnly <- false
            directory.Delete(true)

    let private freshGoalProbe () =
        let before, afterFreeze = mechanicalTree true true
        before.IsEmpty && afterFreeze.IsEmpty,
        sprintf "before=%A afterFreeze=%A" before afterFreeze

    let private freshGoalMechanicalFail () =
        let before, _ = mechanicalTree false false
        List.contains "MUT.mechanical-done-when" before,
        sprintf "findings=%A" before

    let private freshGoalPartialTriple () =
        let root = Directory.CreateTempSubdirectory("ghcp-evidence-partial-")
        let previousBase = Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        let previousMutation = Environment.GetEnvironmentVariable "GHCP_MUTATION_EVIDENCE_BASE"
        try
            Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", null)
            Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", null)
            SelfTestEvidence.write root.FullName "docs/evidence/sample/mutations/one.red.json"
                "{\"schema\":1,\"cases\":[{\"name\":\"fixture.case\",\"passed\":false,\"rule\":\"\",\"rules\":[],\"detail\":\"expected\"}]}\n"
            SelfTestEvidence.write root.FullName "docs/evidence/sample.md"
                "## Mutation proofs\n\n| Id | Mutation | Test | Red log | Green log | Result |\n|---|---|---|---|---|---|\n| one | `.harness/Fixture.fs:1` changes | `harness:fixture.case` | [red](sample/mutations/one.red.json) | [green](sample/mutations/one.green.json) | red |\n"
            let rules = EvidenceGuard.scan root.FullName |> List.map _.Rule
            List.contains "MUT.log-missing" rules && List.contains "MUT.format" rules,
            sprintf "findings=%A" rules
        finally
            Environment.SetEnvironmentVariable("GHCP_EVIDENCE_BASE", previousBase)
            Environment.SetEnvironmentVariable("GHCP_MUTATION_EVIDENCE_BASE", previousMutation)
            for file in root.EnumerateFiles("*", SearchOption.AllDirectories) do
                if file.IsReadOnly then file.IsReadOnly <- false
            root.Delete(true)

    let cases (root: string) : (string * string list * Lazy<bool * string>) list =
        let pathCase () =
            let pathRoot = Path.Combine(Path.GetTempPath(), "ghcp-pathtext-root")
            let pathFile = Path.Combine(pathRoot, "src", "a.cs")
            let relative = PathText.relative (RepoPath.wrap pathRoot) (RepoPath.wrap pathFile)
            let segments = PathText.segments (RepoPath.wrap "src/a.cs")
            let inside = PathText.isUnder (RepoPath.wrap pathRoot) (RepoPath.wrap pathFile)
            let outside = PathText.isUnder (RepoPath.wrap pathRoot) (RepoPath.wrap (Path.Combine(pathRoot + "-other", "a.cs")))
            relative = "src/a.cs" && segments = [ "src"; "a.cs" ] && inside && not outside,
            sprintf "relative='%s' segments=%A" relative segments

        let evaluated ilwarn warningOptOut showRedundant =
            sprintf """{"Properties":{"NoWarn":"%s","WarningsNotAsErrors":"%s","SuppressTrimAnalysisWarnings":"","IlcTreatWarningsAsErrors":"","PublishTrimmed":"true","_TrimmerShowRedundantSuppressions":"%s"}}""" ilwarn warningOptOut showRedundant
        let withoutSdk = evaluated "1701;1702" "" "true"
        let rejectIl2121 name document baseline =
            name, [ "LOCK.il-nowarn" ], lazy (
                let hits = LockfileGuard.classifyEvaluatedProperties document false (Some baseline)
                hits = [ "LOCK.il-nowarn" ], sprintf "%A" hits)

        let run name ruleIds check = name, ruleIds, lazy (let _, passed, detail = check () in passed, detail)
        let rule name guard tree expected = run name [ expected ] (fun () -> expectRule root name guard tree expected)
        let lowerCaseName = "lockfile-guard.fail-nowarn-lowercase"
        let lowercase = lazy (
            let _, passed, detail = expectBothWarningChecks root lowerCaseName "fail-nowarn-lowercase"
            passed, detail)
        let symbolRule = "R9.os-check-outside-platform"
        let tokenRule = "TRUST.banned-name-literal"
        let symbolRules = lazy (rules root "platform-guard" "fail-static-import")

        [ yield! lineCase ()
          yield pathName, [], lazy (pathCase ())
          yield "lockfile-guard.pass-nowarn-sdk-il2121", [], lazy (
              let json = File.ReadAllText(Path.Combine(fixture root "lockfile-guard" "pass-nowarn-sdk-il2121", "msbuild.json"))
              let hits = LockfileGuard.classifyEvaluatedProperties json false (Some withoutSdk)
              hits.IsEmpty, String.Join(", ", hits))
          yield "scrape.process-published-ghcp", [], lazy (publishedLaunchCase root)
          yield rejectIl2121 "lockfile-guard.fail-il2121-warnings-not-as-errors" (evaluated "1701;1702;IL2121" "il2121" "") withoutSdk
          yield rejectIl2121 "lockfile-guard.fail-il2121-bare-number" (evaluated "1701;1702;2121" "" "") withoutSdk
          yield rejectIl2121 "lockfile-guard.fail-il2121-duplicate" (evaluated "1701;1702;IL2121;IL2121" "" "") withoutSdk
          yield rejectIl2121 "lockfile-guard.fail-il2121-not-sdk" (evaluated "1701;1702;IL2121" "" "true") withoutSdk
          yield rejectIl2121 "lockfile-guard.fail-il2121-lowercase" (evaluated "1701;1702;il2121" "" "") withoutSdk
          yield rejectIl2121 "lockfile-guard.fail-il2121-no-append" (evaluated "1701;1702;IL2121" "" "") (evaluated "1701;1702;IL2121" "" "true")
          for name, check in leafCases do yield name, [], lazy (check ())
          yield syntaxValueName, [ tokenRule; symbolRule ], lazy (
              let tokens = rules root "trust-guard" "fail-banned-name-literal"
              List.contains tokenRule tokens && List.contains symbolRule symbolRules.Value,
              sprintf "syntax token: %A; symbol: %A" tokens symbolRules.Value)
          yield unsafeWrapName, [ symbolRule ], lazy (List.contains symbolRule symbolRules.Value, sprintf "wrapped symbol: %A" symbolRules.Value)
          for name, check in primitiveCases () do yield name, [], check
          yield "evidence-guard.goal-status-punctuation", [ "MUT.lifecycle" ], lazy (evidenceStatusPunctuation ())
          yield "evidence-guard.pass-uncommitted-logs", [], lazy (freshGoalProbe ())
          yield "evidence-guard.fail-unbacked-mechanical", [ "MUT.mechanical-done-when" ], lazy (freshGoalMechanicalFail ())
          yield "evidence-guard.fail-partial-triple", [ "MUT.log-missing"; "MUT.format" ], lazy (freshGoalPartialTriple ())
          yield rule "bypass.egress-guard/fail-single-quote-tunit" "egress-guard" "fail-single-quote-tunit" "EGRESS.detector-missing"
          yield "egress-guard.real-rid-neutral-clean", [ "EGRESS.detector-missing" ], lazy (cleanRidNeutralEgress root)
          yield rule "bypass.lockfile-guard/fail-feed-single-quote" "lockfile-guard" "fail-feed-single-quote" "LOCK.feed"
          yield rule "bypass.lockfile-guard/fail-feed-commented-block" "lockfile-guard" "fail-feed-commented-block" "LOCK.feed"
          yield rule "bypass.lockfile-guard/fail-nowarn-entity" "lockfile-guard" "fail-nowarn-entity" "LOCK.il-nowarn"
          yield rule "bypass.lockfile-guard/fail-nowarn-indirection" "lockfile-guard" "fail-nowarn-indirection" "LOCK.il-nowarn"
          yield "bypass.lockfile-guard/fail-nowarn-lowercase", [ "LOCK.il-nowarn" ], lowercase
          yield lowerCaseName, [ "LOCK.il-nowarn" ], lowercase
          yield rule "lockfile-guard.fail-feed-no-clear" "lockfile-guard" "fail-feed-no-clear" "LOCK.feed"
          yield rule "lockfile-guard.fail-feed-source-mapping" "lockfile-guard" "fail-feed-source-mapping" "LOCK.feed"
          yield rule "lockfile-guard.fail-feed-restore-indirection" "lockfile-guard" "fail-feed-restore-indirection" "LOCK.feed"
          yield rule "lockfile-guard.fail-feed-config-path" "lockfile-guard" "fail-feed-config-path" "LOCK.feed"
          yield rule "lockfile-guard.fail-nowarn-il2121-raw" "lockfile-guard" "fail-nowarn-il2121-raw" "LOCK.il-nowarn"
          yield rule "lockfile-guard.fail-nowarn-il2121-indirection" "lockfile-guard" "fail-nowarn-il2121-indirection" "LOCK.il-nowarn"
          yield run multilineName [ "LOCK.il-nowarn" ] (fun () -> expectBothWarningChecks root multilineName "fail-nowarn-multiline")
          yield rule "lockfile-guard.fail-msbuild-import" "lockfile-guard" "fail-unrestored" "LOCK.unrestored"
          yield "lockfile-guard.fail-unrestored", [ "LOCK.unrestored"; "SCAN.restore" ], lazy (unrestoredCase root)
          yield rule "lockfile-guard.fail-feed-missing-sources" "lockfile-guard" "fail-feed-missing-sources" "LOCK.feed"
          yield rule "lockfile-guard.fail-feed-url-delimiter" "lockfile-guard" "fail-feed-url-delimiter" "LOCK.feed"
          yield rule "trust-guard.fail-create-client-literal" "trust-guard" "fail-create-client-literal" "TRUST.create-client-constant"
          yield rule trustName "trust-guard" "fail-banned-name-literal" "TRUST.banned-name-literal"
          yield run "secret-log-guard.pass-acronym" [] (fun () -> expectPass root "secret-log-guard.pass-acronym" "secret-log-guard" "pass-acronym")
          yield rule secretName "secret-log-guard" "fail-acronym-token" "SECRETLOG.banned-placeholder"
          yield! egressCases root ]
