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
        let findings = GuardRegistry.scanTree (fixture root "egress-guard" "evaluated-items") "egress-guard"
        let detected = findings |> List.map (fun finding -> finding.Rule, finding.Path) |> Set.ofList
        [ for project, rule in egressExpected do
              let path = sprintf "tests/%s/%s.csproj" project project
              yield egressName project, Set.contains (rule, path) detected, sprintf "%A" detected
          let paths = egressExpected |> List.map (fun (project, rule) -> rule, sprintf "tests/%s/%s.csproj" project project) |> Set.ofList
          yield egressValidName, detected = paths, sprintf "%A" detected ]

    let private lineName = "linetext.crlf"
    let private pathName = "pathtext.windows-separator"
    let private statusName = "scrape.goal-status-punctuation"
    let private squashName = "scrape.squash-title-exact-id"
    let private multilineName = "lockfile-guard.fail-nowarn-multiline"
    let private secretName = "secret-log-guard.fail-acronym-token"
    let private trustName = "trust-guard.fail-banned-name-literal"

    let primitiveCaseNames = [ lineName; pathName; statusName; squashName; multilineName; secretName; trustName ]

    let private lineCase () =
        let capture = ProcCapture.create 0 "one\r\ntwo\n" "" false false
        let lines = LineText.lines capture
        let oneLine = LineText.single (ProcCapture.create 0 "one\r\n" "" false false)
        lineName,
        (match lines with
         | [ first; second ] ->
             ParsedText.equals (first, RuleTable.one)
             && ParsedText.equals (second, RuleTable.two)
             && ParsedText.equals (oneLine, RuleTable.one)
         | _ -> false),
        sprintf "%d line(s)" lines.Length

    let private primitiveCases () =
        use document = JsonDocument.Parse("[\"Done, awaiting review\",\"fix: Goal 0002d-1 wrong (#9)\",\"fix: Goal 0002d right (#9)\"]")
        let values = document.RootElement
        let status = GoalStatus.firstWord (ParsedText.ofJsonString values.[0])
        let wrongId = SquashTitle.parse [ "0002d" ] (ParsedText.ofJsonString values.[1])
        let rightId = SquashTitle.parse [ "0002d" ] (ParsedText.ofJsonString values.[2])
        [ statusName, status = "Done,", sprintf "first word: %s" status
          squashName, wrongId.IsNone && rightId = Some "0002d", sprintf "wrong=%A right=%A" wrongId rightId ]

    let private unrestoredCase root =
        let path = "src/Ghcp/Ghcp.csproj"
        let tree = fixture root "lockfile-guard" "fail-clean-unrestored"
        let clean = not (File.Exists(Path.Combine(tree, "src/Ghcp/obj/project.assets.json")))
        let evaluation = AnalyzerHostSupport.evaluateMsBuildWithoutRestore tree path [] [ "NoWarn"; "WarningsNotAsErrors" ] []
        let findings = GuardRegistry.scanTree tree "lockfile-guard"
        let rules = findings |> List.choose (fun finding -> if finding.Path = path then Some finding.Rule else None)
        "lockfile-guard.fail-unrestored",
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

        "scrape.process-published-ghcp", passed, "only the published ghcp executable under a supported RID is allowed"

    let cases (root: string) (filter: string option) : (string * bool * string) list =
        let pathRoot = Path.Combine(Path.GetTempPath(), "ghcp-pathtext-root")
        let pathFile = Path.Combine(pathRoot, "src", "a.cs")
        let relative = PathText.relative (RepoPath.wrap pathRoot) (RepoPath.wrap pathFile)
        let segments = PathText.segments (RepoPath.wrap "src/a.cs")
        let inside = PathText.isUnder (RepoPath.wrap pathRoot) (RepoPath.wrap pathFile)
        let outside = PathText.isUnder (RepoPath.wrap pathRoot) (RepoPath.wrap (Path.Combine(pathRoot + "-other", "a.cs")))
        let pathCase =
            pathName,
            (relative = "src/a.cs" && segments = [ "src"; "a.cs" ] && inside && not outside),
            sprintf "relative='%s' segments=%A" relative segments

        let il2121Json = File.ReadAllText(Path.Combine(fixture root "lockfile-guard" "pass-nowarn-sdk-il2121", "msbuild.json"))
        let il2121Hits = LockfileGuard.classifyEvaluatedProperties il2121Json false
        let il2121Case = "lockfile-guard.pass-nowarn-sdk-il2121", il2121Hits.IsEmpty, String.Join(", ", il2121Hits)
        let evaluated ilwarn warningOptOut showRedundant =
            sprintf """{"Properties":{"NoWarn":"%s","WarningsNotAsErrors":"%s","SuppressTrimAnalysisWarnings":"","IlcTreatWarningsAsErrors":"","PublishTrimmed":"true","_TrimmerShowRedundantSuppressions":"%s"}}""" ilwarn warningOptOut showRedundant
        let rejectIl2121 name document =
            let hits = LockfileGuard.classifyEvaluatedProperties document false
            name, hits = [ "LOCK.il-nowarn" ], sprintf "%A" hits

        let selected name = filter |> Option.forall ((=) name)
        let run name check = if selected name then [ check () ] else []
        let rule name guard tree expected = run name (fun () -> expectRule root name guard tree expected)
        let lowerCaseName = "lockfile-guard.fail-nowarn-lowercase"
        let lowerCaseAlias = "bypass.lockfile-guard/fail-nowarn-lowercase"
        let lowercase =
            if selected lowerCaseName || selected lowerCaseAlias then
                let _, passed, detail = expectBothWarningChecks root lowerCaseName "fail-nowarn-lowercase"
                [ for name in [ lowerCaseAlias; lowerCaseName ] do
                      if selected name then yield name, passed, detail ]
            else []

        [ yield lineCase ()
          yield pathCase
          yield il2121Case
          yield publishedLaunchCase root
          yield rejectIl2121 "lockfile-guard.fail-il2121-warnings-not-as-errors" (evaluated "IL2121" "il2121" "")
          yield rejectIl2121 "lockfile-guard.fail-il2121-bare-number" (evaluated "2121" "" "")
          yield rejectIl2121 "lockfile-guard.fail-il2121-duplicate" (evaluated "IL2121;IL2121" "" "")
          yield rejectIl2121 "lockfile-guard.fail-il2121-not-sdk" (evaluated "IL2121" "" "true")
          yield! primitiveCases ()
          yield! rule "bypass.egress-guard/fail-single-quote-tunit" "egress-guard" "fail-single-quote-tunit" "EGRESS.detector-missing"
          yield! rule "bypass.lockfile-guard/fail-feed-single-quote" "lockfile-guard" "fail-feed-single-quote" "LOCK.feed"
          yield! rule "bypass.lockfile-guard/fail-feed-commented-block" "lockfile-guard" "fail-feed-commented-block" "LOCK.feed"
          yield! rule "bypass.lockfile-guard/fail-nowarn-entity" "lockfile-guard" "fail-nowarn-entity" "LOCK.il-nowarn"
          yield! rule "bypass.lockfile-guard/fail-nowarn-indirection" "lockfile-guard" "fail-nowarn-indirection" "LOCK.il-nowarn"
          yield! lowercase
          yield! rule "lockfile-guard.fail-feed-no-clear" "lockfile-guard" "fail-feed-no-clear" "LOCK.feed"
          yield! rule "lockfile-guard.fail-feed-source-mapping" "lockfile-guard" "fail-feed-source-mapping" "LOCK.feed"
          yield! rule "lockfile-guard.fail-nowarn-il2121-raw" "lockfile-guard" "fail-nowarn-il2121-raw" "LOCK.il-nowarn"
          yield! run multilineName (fun () -> expectBothWarningChecks root multilineName "fail-nowarn-multiline")
          yield! rule "lockfile-guard.fail-msbuild-import" "lockfile-guard" "fail-unrestored" "LOCK.unrestored"
          yield! run "lockfile-guard.fail-unrestored" (fun () -> unrestoredCase root)
          yield! rule "lockfile-guard.fail-feed-missing-sources" "lockfile-guard" "fail-feed-missing-sources" "LOCK.feed"
          yield! rule "lockfile-guard.fail-feed-url-delimiter" "lockfile-guard" "fail-feed-url-delimiter" "LOCK.feed"
          yield! rule "trust-guard.fail-create-client-literal" "trust-guard" "fail-create-client-literal" "TRUST.create-client-constant"
          yield! rule trustName "trust-guard" "fail-banned-name-literal" "TRUST.banned-name-literal"
          yield! run "secret-log-guard.pass-acronym" (fun () -> expectPass root "secret-log-guard.pass-acronym" "secret-log-guard" "pass-acronym")
          yield! rule secretName "secret-log-guard" "fail-acronym-token" "SECRETLOG.banned-placeholder"
          if selected egressValidName || (egressExpected |> List.exists (fst >> egressName >> selected)) then
              yield! egressCases root ]
        |> List.filter (fun (name, _, _) -> selected name)
