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

    let private ruleCases : (string * string * string) list =
        [ "chat-max-tokens", "fail-rule-chat-max-tokens",
          "max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens"
          "chat-functions", "fail-rule-chat-functions",
          "functions is on the chat deprecated-field list (chat-functions); action upgrade -> tools"
          "chat-function-call", "fail-rule-chat-function-call",
          "function_call is on the chat deprecated-field list (chat-function-call); action upgrade -> tool_choice"
          "chat-message-function-call", "fail-rule-chat-message-function-call",
          "messages[1].function_call is on the chat deprecated-field list (chat-message-function-call); action upgrade -> tool_calls[0]"
          "chat-function-role", "fail-rule-chat-function-role",
          "messages[1].role is on the chat deprecated-field list (chat-function-role); action upgrade -> role: tool with tool_call_id"
          "chat-prompt-cache-retention", "fail-rule-chat-prompt-cache-retention",
          "prompt_cache_retention is on the chat deprecated-field list (chat-prompt-cache-retention); action drop+count -> lossy_field_ignored:prompt_cache_retention" ]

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

        let expectedCaptureFinding : DeprecatedFieldGuard.DeprecatedFinding =
            { Rule = "DEPRECATED.listed-field"
              Path = "requests-1-00000000000000000000000000000001.jsonl"
              Line = 0
              Message = "functions is on the chat deprecated-field list (chat-functions); action upgrade -> tools" }

        let captureMatched =
            captures.Files = 2
            && captures.Requests = 2
            && captures.Findings = [ expectedCaptureFinding ]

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
            |> List.map (fun (ruleId, caseName, expectedMessage) ->
                let findings = DeprecatedFieldGuard.scan (fixtureRoot root caseName)

                let expected : DeprecatedFieldGuard.DeprecatedFinding =
                    { Rule = "DEPRECATED.listed-field"
                      Path = "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json"
                      Line = 0
                      Message = expectedMessage }

                let matched = findings = [ expected ]

                (sprintf "deprecated-field-guard.fail-rule-%s" ruleId, matched, describe findings))

        let twoFields = DeprecatedFieldGuard.scan (fixtureRoot root "fail-two-fields")

        let expectedTwoFields : DeprecatedFieldGuard.DeprecatedFinding list =
            [ { Rule = "DEPRECATED.listed-field"
                Path = "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json"
                Line = 0
                Message = "max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens" }
              { Rule = "DEPRECATED.listed-field"
                Path = "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json"
                Line = 0
                Message = "messages[1].function_call is on the chat deprecated-field list (chat-message-function-call); action upgrade -> tool_calls[0]" } ]

        [ yield!
              [ ("deprecated-field-guard.fail-capture",
                 captureMatched,
                 sprintf "%d files, %d requests, %s" captures.Files captures.Requests (describe captures.Findings))
                ("deprecated-field-guard.fail-empty",
                 List.contains "DEPRECATED.no-files" empty,
                 (if empty.IsEmpty then "0 findings" else String.concat ", " (List.distinct empty)))
                ("deprecated-field-guard.fail-capture-record",
                 recordMatches,
                 sprintf "%d files, %d requests, %s" recordScan.Files recordScan.Requests (describe recordScan.Findings)) ]
          yield! ruleResults
          yield
              ("deprecated-field-guard.fail-two-fields",
               twoFields = expectedTwoFields,
               sprintf "%d findings: %s" twoFields.Length (describe twoFields))
          yield coverageCase ()
          yield listOutsideRepoCase () ]
