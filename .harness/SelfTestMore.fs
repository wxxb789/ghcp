namespace Ghcp.Harness

module SelfTestMore =

    open System
    open System.IO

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

    let cases (root: string) : (string * bool * string) list =
        let capture = ProcCapture.create 0 "one\r\ntwo\n" "" false false
        let lines = LineText.lines capture
        let lineCase =
            "linetext.crlf",
            (lines.Length = 2 && String.Equals(lines.[0].Text, "one", StringComparison.Ordinal) && String.Equals(lines.[1].Text, "two", StringComparison.Ordinal)),
            sprintf "%d line(s)" lines.Length

        let pathRoot = Path.Combine(Path.GetTempPath(), "ghcp-pathtext-root")
        let pathFile = Path.Combine(pathRoot, "src", "a.cs")
        let relative = PathText.relative (RepoPath.wrap pathRoot) (RepoPath.wrap pathFile)
        let segments = PathText.segments (RepoPath.wrap "src/a.cs")
        let pathCase =
            "pathtext.windows-separator",
            (String.Equals(relative, "src/a.cs", StringComparison.Ordinal) && segments = [ "src"; "a.cs" ]),
            sprintf "relative='%s' segments=%A" relative segments

        let il2121Json = File.ReadAllText(Path.Combine(fixture root "lockfile-guard" "pass-nowarn-sdk-il2121", "msbuild.json"))
        let il2121Hits = LockfileGuard.classifyEvaluatedProperties il2121Json false
        let il2121Case = "lockfile-guard.pass-nowarn-sdk-il2121", il2121Hits.IsEmpty, String.Join(", ", il2121Hits)

        let bypassCases =
            [ expectRule root "bypass.egress-guard/fail-single-quote-tunit" "egress-guard" "fail-single-quote-tunit" "EGRESS.detector-missing"
              expectRule root "bypass.lockfile-guard/fail-feed-single-quote" "lockfile-guard" "fail-feed-single-quote" "LOCK.feed"
              expectRule root "bypass.lockfile-guard/fail-feed-commented-block" "lockfile-guard" "fail-feed-commented-block" "LOCK.feed"
              expectRule root "bypass.lockfile-guard/fail-nowarn-entity" "lockfile-guard" "fail-nowarn-entity" "LOCK.il-nowarn"
              expectRule root "bypass.lockfile-guard/fail-nowarn-indirection" "lockfile-guard" "fail-nowarn-indirection" "LOCK.il-nowarn"
              expectRule root "bypass.lockfile-guard/fail-nowarn-lowercase" "lockfile-guard" "fail-nowarn-lowercase" "LOCK.il-nowarn"
              expectRule root "bypass.trust-guard/fail-allowlist-comment" "trust-guard" "fail-allowlist-missing" "TRUST.allowlist-missing" ]

        let lockfileCases =
            [ expectRule root "lockfile-guard.fail-feed-no-clear" "lockfile-guard" "fail-feed-no-clear" "LOCK.feed"
              expectRule root "lockfile-guard.fail-feed-source-mapping" "lockfile-guard" "fail-feed-source-mapping" "LOCK.feed"
              expectRule root "lockfile-guard.fail-nowarn-il2121-raw" "lockfile-guard" "fail-nowarn-il2121-raw" "LOCK.il-nowarn"
              expectRule root "lockfile-guard.fail-nowarn-multiline" "lockfile-guard" "fail-nowarn-multiline" "LOCK.il-nowarn"
              expectRule root "lockfile-guard.fail-unrestored" "lockfile-guard" "fail-unrestored" "LOCK.unrestored" ]

        let trustCases =
            [ expectRule root "trust-guard.fail-create-client-literal" "trust-guard" "fail-create-client-literal" "TRUST.create-client-constant"
              expectRule root "trust-guard.fail-banned-name-literal" "trust-guard" "fail-banned-name-literal" "TRUST.banned-name-literal" ]

        let secretCases =
            [ expectPass root "secret-log-guard.pass-acronym" "secret-log-guard" "pass-acronym"
              expectRule root "secret-log-guard.fail-acronym-token" "secret-log-guard" "fail-acronym-token" "SECRETLOG.banned-placeholder" ]

        let filterLine = FilterOutcome.line "no-such-case"
        let filterExit = FilterOutcome.exitFor 0 (Some "no-such-case")
        let cliCase =
            "cli.zero-match-filter",
            (filterExit = Some 1 && String.Equals(filterLine, "0 cases matched filter 'no-such-case'", StringComparison.Ordinal)),
            filterLine

        [ lineCase; pathCase; il2121Case; cliCase ]
        @ bypassCases
        @ lockfileCases
        @ trustCases
        @ secretCases
