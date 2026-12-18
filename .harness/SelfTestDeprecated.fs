namespace Ghcp.Harness

/// The `deprecated-field-guard` self-test cases the shared fixture loops cannot reach: captures mode,
/// where the wire comes from the captured request path, the zero-file finding, one planted fixture per
/// listed rule, a malformed capture record, and the per-source captures coverage threshold.
module SelfTestDeprecated =

    open System
    open System.IO

    let private fixtureRoot (root: string) (case: string) : string =
        Path.Combine(root, ".harness", "fixtures", "deprecated-field-guard", case)

    let private describe (findings: DeprecatedFieldGuard.DeprecatedFinding list) : string =
        if findings.IsEmpty then
            "0 findings"
        else
            findings |> List.map (fun finding -> finding.Rule) |> List.distinct |> String.concat ", "

    let private ruleCases : (string * string) list =
        [ "chat-max-tokens", "fail-rule-chat-max-tokens"
          "chat-functions", "fail-rule-chat-functions"
          "chat-function-call", "fail-rule-chat-function-call"
          "chat-message-function-call", "fail-rule-chat-message-function-call"
          "chat-function-role", "fail-rule-chat-function-role"
          "chat-prompt-cache-retention", "fail-rule-chat-prompt-cache-retention" ]

    let private coverageCase () : string * bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-coverage-" + Guid.NewGuid().ToString("N"))

        try
            let testDirectory = Path.Combine(tree, "artifacts", "mock-captures", "test", "HostTests")
            let smokeDirectory = Path.Combine(tree, "artifacts", "mock-captures", "smoke")
            Directory.CreateDirectory testDirectory |> ignore
            File.WriteAllText(Path.Combine(testDirectory, "requests-1.jsonl"), "{}\n")
            let afterTest = MockCaptures.missingSources tree
            Directory.CreateDirectory smokeDirectory |> ignore
            File.WriteAllText(Path.Combine(smokeDirectory, "requests-2.jsonl"), "{}\n")
            let afterBoth = MockCaptures.missingSources tree
            let detail = MockCaptures.coverageDetail tree

            ("deprecated-field-guard.captures-coverage",
             afterTest = [ "smoke" ]
             && afterBoth.IsEmpty
             && detail.Contains("test 1 capture files >= 1", StringComparison.Ordinal)
             && detail.Contains("smoke 1 capture files >= 1", StringComparison.Ordinal),
             sprintf
                 "after test missing=[%s]; after both missing=[%s]; %s"
                 (String.concat ", " afterTest)
                 (String.concat ", " afterBoth)
                 detail)
        finally
            if Directory.Exists tree then
                try
                    Directory.Delete(tree, recursive = true)
                with _ ->
                    ()

    let private listOutsideRepoCase () : string * bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-outside-" + Guid.NewGuid().ToString("N"))

        try
            Directory.CreateDirectory tree |> ignore

            File.WriteAllText(
                Path.Combine(tree, "requests-1.jsonl"),
                """{"path":"/chat/completions","body":"{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"hello\"}],\"max_tokens\":64}"}"""
                + "\n")

            let scan = DeprecatedFieldGuard.scanCaptures tree

            let matched =
                scan.Findings
                |> List.exists (fun finding ->
                    finding.Rule = "DEPRECATED.listed-field"
                    && finding.Message.Contains("(chat-max-tokens)", StringComparison.Ordinal))

            ("deprecated-field-guard.list-outside-repo",
             scan.Files = 1 && scan.Requests = 1 && matched,
             sprintf "%d files, %d requests, %s" scan.Files scan.Requests (describe scan.Findings))
        finally
            if Directory.Exists tree then
                try
                    Directory.Delete(tree, recursive = true)
                with _ ->
                    ()

    let cases (root: string) : (string * bool * string) list =
        let captures = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture")

        let captureRules =
            captures.Findings |> List.map (fun finding -> finding.Rule)

        let recordScan = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture-record")

        let recordMatches =
            recordScan.Findings
            |> List.exists (fun finding ->
                finding.Rule = "DEPRECATED.capture-record"
                && finding.Path = "requests-1.jsonl"
                && finding.Line = 2)

        let empty =
            GuardRegistry.scanTree (fixtureRoot root "fail-empty") "deprecated-field-guard"
            |> List.map (fun finding -> finding.Rule)

        let ruleResults =
            ruleCases
            |> List.map (fun (ruleId, caseName) ->
                let findings = DeprecatedFieldGuard.scan (fixtureRoot root caseName)

                let matched =
                    findings.Length = 1
                    && (findings
                        |> List.forall (fun finding ->
                            finding.Rule = "DEPRECATED.listed-field"
                            && finding.Message.Contains("(" + ruleId + ")", StringComparison.Ordinal)))

                (sprintf "deprecated-field-guard.fail-rule-%s" ruleId, matched, describe findings))

        [ yield!
              [ ("deprecated-field-guard.fail-capture",
                 List.contains "DEPRECATED.listed-field" captureRules,
                 sprintf "%d files, %d requests, %s" captures.Files captures.Requests (describe captures.Findings))
                ("deprecated-field-guard.fail-empty",
                 List.contains "DEPRECATED.no-files" empty,
                 (if empty.IsEmpty then "0 findings" else String.concat ", " (List.distinct empty)))
                ("deprecated-field-guard.fail-capture-record",
                 recordMatches,
                 sprintf "%d files, %d requests, %s" recordScan.Files recordScan.Requests (describe recordScan.Findings)) ]
          yield! ruleResults
          yield coverageCase ()
          yield listOutsideRepoCase () ]
