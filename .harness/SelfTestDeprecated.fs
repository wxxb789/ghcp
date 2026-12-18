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

    let private expectedListInvalid (message: string) : DeprecatedFieldGuard.DeprecatedFinding =
        { Rule = "DEPRECATED.list-invalid"
          Path = ".harness/deprecated-fields.json"
          Line = 0
          Message = message }

    let private formatFindings (findings: DeprecatedFieldGuard.DeprecatedFinding list) : string =
        if findings.IsEmpty then
            "0 findings"
        else
            findings |> List.map DeprecatedFieldGuard.format |> String.concat "; "

    let private listCase
        (root: string)
        (listName: string)
        (files: int)
        (requests: int)
        (expected: DeprecatedFieldGuard.DeprecatedFinding list)
        (caseName: string)
        : string * bool * string =
        let scan =
            DeprecatedFieldGuard.scanCapturesWith
                (Path.Combine(fixtureRoot root "lists", listName))
                (fixtureRoot root "fail-list-responses")

        (caseName,
         scan.Files = files && scan.Requests = requests && scan.Findings = expected,
         sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings))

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

        let maxTokensMessage =
            "max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens"

        let listCases : (string * bool * string) list =
            let captureDir = fixtureRoot root "fail-list-responses"

            let responsesRule : DeprecatedFieldGuard.DeprecatedFinding =
                { Rule = "DEPRECATED.listed-field"
                  Path = "requests-1.jsonl"
                  Line = 0
                  Message = "legacy is on the responses deprecated-field list (r); action 400" }

            let malformed =
                DeprecatedFieldGuard.scanCapturesWith
                    (Path.Combine(fixtureRoot root "lists", "L7-malformed.json"))
                    captureDir

            let malformedMatched =
                malformed.Files = 0
                && malformed.Requests = 0
                && match malformed.Findings with
                   | [ finding ] ->
                       finding.Rule = "DEPRECATED.list-invalid"
                       && finding.Path = ".harness/deprecated-fields.json"
                       && finding.Line = 0
                       && not (String.IsNullOrWhiteSpace finding.Message)
                   | _ -> false

            let missing =
                DeprecatedFieldGuard.scanCapturesWith
                    (Path.Combine(fixtureRoot root "lists", "does-not-exist.json"))
                    captureDir

            let expectedMissing : DeprecatedFieldGuard.DeprecatedFinding =
                { Rule = "DEPRECATED.list-missing"
                  Path = ".harness/deprecated-fields.json"
                  Line = 0
                  Message = "the per-wire deprecated-field list is missing, so no field was checked" }

            [ listCase root "L1-entry-no-action.json" 0 0 [ expectedListInvalid "a chat entry has no id, path or action" ]
                  "deprecated-field-guard.list-entry-invalid"
              listCase root "L2-wire-missing.json" 0 0 [ expectedListInvalid "wires.messages is missing or is not an array" ]
                  "deprecated-field-guard.list-wire-missing"
              listCase root "L3-all-empty.json" 0 0 [ expectedListInvalid "the list has no entries, so no field was checked" ]
                  "deprecated-field-guard.list-no-entries"
              listCase root "L4-responses-rule.json" 1 1 [ responsesRule ]
                  "deprecated-field-guard.list-responses-rule"
              listCase root "L5-wires-not-object.json" 0 0 [ expectedListInvalid "wires is missing or is not an object" ]
                  "deprecated-field-guard.list-wires-not-object"
              listCase root "L6-wire-not-array.json" 0 0 [ expectedListInvalid "wires.chat is missing or is not an array" ]
                  "deprecated-field-guard.list-wire-not-array"
              "deprecated-field-guard.list-malformed",
              malformedMatched,
              sprintf "%d files, %d requests, %s" malformed.Files malformed.Requests (formatFindings malformed.Findings)
              "deprecated-field-guard.list-missing",
              missing.Files = 0 && missing.Requests = 0 && missing.Findings = [ expectedMissing ],
              sprintf "%d files, %d requests, %s" missing.Files missing.Requests (formatFindings missing.Findings) ]

        let benchFindings = DeprecatedFieldGuard.scan (fixtureRoot root "fail-bench-scenario")

        let expectedBench : DeprecatedFieldGuard.DeprecatedFinding list =
            [ { Rule = "DEPRECATED.listed-field"
                Path = "bench/scenarios/s9/upstream.chat.json"
                Line = 0
                Message = maxTokensMessage } ]

        let fileInvalid = DeprecatedFieldGuard.scan (fixtureRoot root "fail-file-invalid")

        let fileInvalidMatched =
            match fileInvalid with
            | [ finding ] ->
                finding.Rule = "DEPRECATED.file-invalid"
                && finding.Path = "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json"
                && finding.Line = 0
                && finding.Message.StartsWith("expected-upstream file is not a JSON document: ", StringComparison.Ordinal)
            | _ -> false

        let mixed = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture-mixed")

        let expectedMixed :
            DeprecatedFieldGuard.DeprecatedFinding list =
            [ { Rule = "DEPRECATED.listed-field"
                Path = "requests-2.jsonl"
                Line = 0
                Message = maxTokensMessage }
              { Rule = "DEPRECATED.listed-field"
                Path = "requests-1.jsonl"
                Line = 0
                Message = maxTokensMessage }
              { Rule = "DEPRECATED.capture-body"
                Path = "requests-1.jsonl"
                Line = 4
                Message = "a chat request was captured without a body, so it could not be checked" } ]

        let mixedMatched =
            mixed.Files = 2
            && mixed.Requests = 6
            && match mixed.Findings with
               | [ first; second; third; fourth ] ->
                   [ first; second; third ] = expectedMixed
                   && fourth.Rule = "DEPRECATED.capture-body"
                   && fourth.Path = "requests-1.jsonl"
                   && fourth.Line = 5
                   && fourth.Message.StartsWith("a captured chat request body is not JSON: ", StringComparison.Ordinal)
               | _ -> false

        let captureEmptyRoot = fixtureRoot root "fail-empty"
        let emptyCaptures = DeprecatedFieldGuard.scanCaptures captureEmptyRoot

        let expectedEmptyCapture : DeprecatedFieldGuard.DeprecatedFinding list =
            [ { Rule = "DEPRECATED.no-files"
                Path = captureEmptyRoot.Replace('\\', '/')
                Line = 0
                Message = "scanned no files, so the guard proved nothing" } ]

        let missingDirectory = Path.Combine(captureEmptyRoot, "no-such-directory")
        let missingCaptures = DeprecatedFieldGuard.scanCaptures missingDirectory

        let expectedMissingCapture : DeprecatedFieldGuard.DeprecatedFinding list =
            [ { Rule = "DEPRECATED.no-files"
                Path = missingDirectory.Replace('\\', '/')
                Line = 0
                Message = "scanned no files, so the guard proved nothing" } ]

        let messagesCaptures = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture-messages")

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
          yield! listCases
          yield
              ("deprecated-field-guard.fail-bench-scenario",
               benchFindings = expectedBench,
               formatFindings benchFindings)
          yield
              ("deprecated-field-guard.fail-file-invalid",
               fileInvalidMatched,
               formatFindings fileInvalid)
          yield
              ("deprecated-field-guard.fail-capture-mixed",
               mixedMatched,
               sprintf "%d files, %d requests, %s" mixed.Files mixed.Requests (formatFindings mixed.Findings))
          yield
              ("deprecated-field-guard.fail-capture-empty",
               emptyCaptures.Files = 0
               && emptyCaptures.Requests = 0
               && emptyCaptures.Findings = expectedEmptyCapture,
               sprintf "%d files, %d requests, %s" emptyCaptures.Files emptyCaptures.Requests (formatFindings emptyCaptures.Findings))
          yield
              ("deprecated-field-guard.fail-capture-missing-dir",
               missingCaptures.Files = 0
               && missingCaptures.Requests = 0
               && missingCaptures.Findings = expectedMissingCapture,
               sprintf "%d files, %d requests, %s" missingCaptures.Files missingCaptures.Requests (formatFindings missingCaptures.Findings))
          yield
              ("deprecated-field-guard.fail-capture-messages",
               messagesCaptures.Files = 1
               && messagesCaptures.Requests = 1
               && messagesCaptures.Findings.IsEmpty,
               sprintf "%d files, %d requests, %s" messagesCaptures.Files messagesCaptures.Requests (formatFindings messagesCaptures.Findings))
          yield coverageCase ()
          yield listOutsideRepoCase () ]
