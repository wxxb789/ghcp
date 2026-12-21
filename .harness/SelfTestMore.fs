namespace Ghcp.Harness

module SelfTestMore =

    open System
    open System.IO
    open System.Text.Json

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

    let primitiveCaseNames = [ lineName; pathName; squashName; multilineName; secretName; trustName ]

    let private lineCase () =
        let capture = ProcCapture.create 0 "one\r\ntwo\n" "" false false
        let lines = LineText.lines capture
        let oneLine = LineText.single (ProcCapture.create 0 "one\r\n" "" false false)
        (match lines with
         | [ first; second ] ->
             ParsedText.equals (first, RuleTable.one)
             && ParsedText.equals (second, RuleTable.two)
             && ParsedText.equals (oneLine, RuleTable.one)
         | _ -> false),
        sprintf "%d line(s)" lines.Length

    let private primitiveCases () =
        let parse index read =
            use document = JsonDocument.Parse("[\"fix: Goal 0002d-1 wrong (#9)\",\"fix: Goal 0002d right (#9)\"]")
            read (ParsedText.ofJsonString document.RootElement.[index])

        [ (squashName, lazy (
              let wrongId = parse 0 (SquashTitle.parse [ "0002d" ])
              let rightId = parse 1 (SquashTitle.parse [ "0002d" ])
              wrongId.IsNone && rightId = Some "0002d", sprintf "wrong=%A right=%A" wrongId rightId)) ]

    let private evidenceStatusPunctuation () =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-goal-status-")
        let stem = "0041-status"
        let goal = "goals/" + stem + ".md"
        try
            Directory.CreateDirectory(Path.Combine(directory.FullName, "goals")) |> ignore
            let check fileStatus tableStatus frozen =
                File.WriteAllText(Path.Combine(directory.FullName, goal), "# Status\n\nStatus: " + fileStatus + "\n")
                EvidenceLifecycle.lifecycleFindings directory.FullName [ (stem, tableStatus, 1) ] frozen []
                |> List.map (fun f -> f.Rule, f.Path, f.Message)
            let doneWithNotes = check "Done (file note)" "Done (table note)" [ stem ]
            let badFile = check "Done, file note" "Done" [ stem ]
            let badTable = check "Done" "Done, table note" [ stem ]
            let onlyBadStatus = check "Ready" "Done, table note" []
            let invalidTable = "MUT.lifecycle", "docs/design.md", "goal 0041-status has unrecognized goal-table status 'Done,'"
            let mismatch tableDone fileDone =
                "MUT.lifecycle", "docs/design.md", sprintf "goal 0041-status disagrees: goal-table Done=%b, goal-file Done=%b, frozen=true" tableDone fileDone
            (doneWithNotes.IsEmpty
             && badFile = [ ("MUT.lifecycle", goal, "unrecognized goal status 'Done,'"); mismatch true false ]
             && badTable = [ invalidTable; mismatch false true ]
             && onlyBadStatus = [ invalidTable ]),
            sprintf "valid=%A, file=%A, table=%A, non-frozen=%A" doneWithNotes badFile badTable onlyBadStatus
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

        [ yield lineName, [], lazy (lineCase ())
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
          for name, check in primitiveCases () do yield name, [], check
          yield "evidence-guard.goal-status-punctuation", [ "MUT.lifecycle" ], lazy (evidenceStatusPunctuation ())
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
