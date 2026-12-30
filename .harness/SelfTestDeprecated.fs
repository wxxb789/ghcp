namespace Ghcp.Harness

/// The `deprecated-field-guard` self-test cases the shared fixture loops cannot reach: captures mode,
/// where the wire comes from the captured request path, the zero-file finding, one planted fixture per
/// listed rule, a malformed capture record, and the per-source captures coverage threshold.
module SelfTestDeprecated =

    open System
    open System.IO
    open System.Text.Json
    open System.Text.Json.Nodes

    let private fixtureRoot (root: string) (case: string) : string =
        Path.Combine(root, ".harness", "fixtures", "deprecated-field-guard", case)

    let private scanFixture (root: string) (case: string) : DeprecatedFieldGuard.FixtureScan =
        let directory = fixtureRoot root case
        DeprecatedFieldGuard.scanWith directory (Repo.treeFiles directory)

    let private fixtureFilesFor (root: string) (case: string) : (string * string) list =
        let directory = fixtureRoot root case
        DeprecatedFieldGuard.fixtureFilesFrom (Repo.treeFiles directory)

    let private describe (findings: DeprecatedFieldGuard.DeprecatedFinding list) : string =
        if findings.IsEmpty then
            "0 findings"
        else
            findings |> List.map (fun finding -> finding.Rule) |> List.distinct |> String.concat ", "

    let private formatSources (sources: DeprecatedFieldGuard.CaptureSourceScan list) : string =
        sources
        |> List.map (fun source -> sprintf "%s %d files/%d requests" source.Name source.Files source.Requests)
        |> String.concat ", "

    let private chatRulePath = "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/case.out.chat.json"
    let private messagesRulePath = "tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/case.out.messages.json"
    let private responsesRulePath = "tests/Ghcp.CodecTests/Fixtures/CopilotResponsesWire/case.out.responses.json"
    let private maxTokensMessage =
        "max_tokens is on the chat deprecated-field list (chat-max-tokens); action upgrade -> max_completion_tokens"

    let private ruleCases : (string * string * string * string) list =
        [ ("chat-max-tokens", "fail-rule-chat-max-tokens", chatRulePath, maxTokensMessage)
          ("chat-functions", "fail-rule-chat-functions", chatRulePath,
           "functions is on the chat deprecated-field list (chat-functions); action upgrade -> tools")
          ("chat-function-call", "fail-rule-chat-function-call", chatRulePath,
           "function_call is on the chat deprecated-field list (chat-function-call); action upgrade -> tool_choice")
          ("chat-message-function-call", "fail-rule-chat-message-function-call", chatRulePath,
           "messages[1].function_call is on the chat deprecated-field list (chat-message-function-call); action upgrade -> tool_calls[0]")
          ("chat-function-role", "fail-rule-chat-function-role", chatRulePath,
           "messages[1].role is on the chat deprecated-field list (chat-function-role); action upgrade -> role: tool with tool_call_id")
          ("chat-prompt-cache-retention", "fail-rule-chat-prompt-cache-retention", chatRulePath,
           "prompt_cache_retention is on the chat deprecated-field list (chat-prompt-cache-retention); action drop+count -> lossy_field_ignored:prompt_cache_retention")
          ("messages-output-format", "fail-rule-messages-output-format", messagesRulePath,
           "output_format is on the messages deprecated-field list (messages-output-format); action upgrade -> output_config.format") ]

    let private coverageCase () : bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-coverage-" + Guid.NewGuid().ToString("N"))

        try
            let run = MockCaptures.createRun tree
            let testDirectory = MockCaptures.testDirectory run
            let smokeDirectory = MockCaptures.smokeDirectory run
            Directory.CreateDirectory testDirectory |> ignore
            let generative = """{"path":"/chat/completions","body":"{}"}""" + "\n"
            File.WriteAllText(Path.Combine(testDirectory, "requests-1.jsonl"), generative)

            let afterTest = DeprecatedFieldGuard.evaluateCaptureRun run

            Directory.CreateDirectory smokeDirectory |> ignore
            let smokeFile = Path.Combine(smokeDirectory, "requests-2.jsonl")
            File.WriteAllText(smokeFile, """{"path":"/models","body":"{}"}""" + "\n")

            let afterNonGenerative = DeprecatedFieldGuard.evaluateCaptureRun run

            File.AppendAllText(smokeFile, generative)

            let afterBoth = DeprecatedFieldGuard.evaluateCaptureRun run

            let missingSmokeRun = MockCaptures.createRun tree
            let missingSmokeTest = MockCaptures.testDirectory missingSmokeRun
            Directory.CreateDirectory missingSmokeTest |> ignore
            File.WriteAllText(Path.Combine(missingSmokeTest, "requests-1.jsonl"), generative)
            let missingSmoke = DeprecatedFieldGuard.evaluateCaptureRun missingSmokeRun

            let missingTestRun = MockCaptures.createRun tree
            let missingTestSmoke = MockCaptures.smokeDirectory missingTestRun
            Directory.CreateDirectory missingTestSmoke |> ignore
            File.WriteAllText(Path.Combine(missingTestSmoke, "requests-1.jsonl"), generative)
            let missingTest = DeprecatedFieldGuard.evaluateCaptureRun missingTestRun

            let detail testFiles testRequests smokeFiles smokeRequests =
                sprintf
                    "test %d capture files, %d upstream requests >= 1, smoke %d capture files, %d upstream requests >= 1"
                    testFiles testRequests smokeFiles smokeRequests

            let passed =
                afterTest.Ok = false
                && afterTest.Coverage.Missing = [ "smoke" ]
                && afterTest.Coverage.Detail = detail 1 1 0 0
                && afterNonGenerative.Ok = false
                && afterNonGenerative.Coverage.Missing = [ "smoke" ]
                && afterNonGenerative.Coverage.Detail = detail 1 1 1 0
                && afterBoth.Ok
                && afterBoth.Coverage.Missing.IsEmpty
                && afterBoth.Coverage.Detail = detail 1 1 1 1
                && afterBoth.Sources = [ "test", testDirectory; "smoke", smokeDirectory ]
                && missingTest.Ok = false
                && missingTest.Coverage.Missing = [ "test" ]
                && missingTest.Coverage.Detail = detail 0 0 1 1
                && missingSmoke.Ok = false
                && missingSmoke.Coverage.Missing = [ "smoke" ]
                && missingSmoke.Coverage.Detail = detail 1 1 0 0

            (passed,
             sprintf
                 "after test missing=[%s] ok=%b; after non-generative missing=[%s]; missing test=[%s]; missing smoke=[%s]; after both missing=[%s]; %s"
                 (String.concat ", " afterTest.Coverage.Missing)
                 afterTest.Ok
                 (String.concat ", " afterNonGenerative.Coverage.Missing)
                 (String.concat ", " missingTest.Coverage.Missing)
                 (String.concat ", " missingSmoke.Coverage.Missing)
                 (String.concat ", " afterBoth.Coverage.Missing)
                 afterBoth.Coverage.Detail)
        finally
            if Directory.Exists tree then
                try
                    Directory.Delete(tree, recursive = true)
                with _ ->
                    ()

    let private scopedCase () : bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-scoped-" + Guid.NewGuid().ToString("N"))

        try
            let run = MockCaptures.createRun tree
            let testDirectory = MockCaptures.testDirectory run
            let smokeDirectory = MockCaptures.smokeDirectory run
            Directory.CreateDirectory testDirectory |> ignore

            File.WriteAllText(
                Path.Combine(tree, "requests-stale.jsonl"),
                """{"path":"/chat/completions","body":"{\"model\":\"m\",\"max_tokens\":64}"}"""
                + "\n"
            )

            let clean = """{"path":"/chat/completions","body":"{\"model\":\"m\",\"messages\":[]}"}""" + "\n"
            File.WriteAllText(Path.Combine(testDirectory, "requests-1.jsonl"), clean)
            let beforeSmoke = DeprecatedFieldGuard.evaluateCaptureRun run

            let expectedBefore : DeprecatedFieldGuard.CaptureSourceScan list =
                [ { Name = "test"; Files = 1; Requests = 1 }
                  { Name = "smoke"; Files = 0; Requests = 0 } ]

            Directory.CreateDirectory smokeDirectory |> ignore
            File.WriteAllText(Path.Combine(smokeDirectory, "requests-1.jsonl"), clean)
            let afterBoth = DeprecatedFieldGuard.evaluateCaptureRun run

            let expectedAfter : DeprecatedFieldGuard.CaptureSourceScan list =
                [ { Name = "test"; Files = 1; Requests = 1 }
                  { Name = "smoke"; Files = 1; Requests = 1 } ]

            let recursive = DeprecatedFieldGuard.scanCaptures tree

            let staleFinding =
                recursive.Findings
                |> List.exists (fun finding ->
                    finding.Rule = "DEPRECATED.listed-field"
                    && finding.Path = "requests-stale.jsonl"
                    && finding.Message = maxTokensMessage)

            let passed =
                beforeSmoke.Ok = false
                && beforeSmoke.Coverage.Missing = [ "smoke" ]
                && beforeSmoke.Scan.Files = 1
                && beforeSmoke.Scan.Requests = 1
                && beforeSmoke.Scan.Findings.IsEmpty
                && beforeSmoke.Scan.Sources = expectedBefore
                && afterBoth.Ok
                && afterBoth.Scan.Files = 2
                && afterBoth.Scan.Requests = 2
                && afterBoth.Scan.Findings.IsEmpty
                && afterBoth.Scan.Sources = expectedAfter
                && recursive.Files = 3
                && recursive.Requests = 3
                && staleFinding

            (passed,
             sprintf
                 "before smoke [%s]; after both [%s]; recursive %d files, %d requests, stale %b"
                 (formatSources beforeSmoke.Scan.Sources)
                 (formatSources afterBoth.Scan.Sources)
                 recursive.Files
                 recursive.Requests
                 staleFinding)
        finally
            if Directory.Exists tree then
                try
                    Directory.Delete(tree, recursive = true)
                with _ ->
                    ()

    let private listOutsideRepoCase () : bool * string =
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
                    && finding.Path = "requests-1.jsonl"
                    && finding.Line = 1
                    && finding.Message = maxTokensMessage)

            (scan.Files = 1 && scan.Requests = 1 && matched,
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
        ()
        : bool * string =
        let scan =
            DeprecatedFieldGuard.scanCapturesWith
                (Path.Combine(fixtureRoot root "lists", listName))
                (fixtureRoot root "fail-list-responses")

        (scan.Files = files && scan.Requests = requests && scan.Findings = expected,
         sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings))

    let private mustFailPlantCase initTempGitTree (root: string) : bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-plant-" + Guid.NewGuid().ToString("N"))

        try
            SelfTestDeprecatedExtra.copyTrackedTree initTempGitTree root tree
            let untracked = "tests/Untracked/Fixtures/contaminant.out.chat.json"
            let contaminant = Path.Combine(tree, untracked)
            Directory.CreateDirectory(Repo.parentDirectory contaminant) |> ignore
            File.WriteAllText(contaminant, """{"max_tokens":1}""")

            let cleanJson = Path.Combine(tree, "clean.json")
            let plantedJson = Path.Combine(tree, "planted.json")
            let cleanExit = SelfTestDeprecatedExtra.runGuardInProcess tree cleanJson

            let cleanOk =
                match SelfTestDeprecatedExtra.readGuardJson cleanJson with
                | Some(scanned, findings) -> cleanExit = 0 && scanned >= 1 && findings.IsEmpty
                | None -> false

            let target =
                DeprecatedFieldGuard.fixtureFilesFrom(Repo.treeFiles tree)
                |> List.tryFind (fun (wire, relative) ->
                    match MockCaptures.pathParts relative with
                    | _, "tests" :: _ -> wire = "chat" && relative <> untracked
                    | _ -> false)

            let plantedOk, plantedDetail =
                match target with
                | None -> false, "no *.out.chat.json fixture in the temp copy"
                | Some(_, relative) ->
                    let path = Path.Combine(tree, relative)
                    let node = JsonNode.Parse(File.ReadAllText path).AsObject()
                    node["max_tokens"] <- JsonValue.Create(64)
                    File.WriteAllText(path, node.ToJsonString())

                    let exit = SelfTestDeprecatedExtra.runGuardInProcess tree plantedJson

                    match SelfTestDeprecatedExtra.readGuardJson plantedJson with
                    | Some(scanned, findings) ->
                        let listed =
                            findings
                            |> List.exists (fun (rule, findingPath) ->
                                rule = "DEPRECATED.listed-field" && findingPath = relative)

                        (exit = 1 && scanned >= 1 && listed,
                         sprintf "planted exit %d, scanned %d, path %s listed %b" exit scanned relative listed)
                    | None -> false, sprintf "planted exit %d, JSON missing" exit

            (cleanOk && plantedOk,
             sprintf "clean exit %d ok %b; %s" cleanExit cleanOk plantedDetail)
        finally
            if Directory.Exists tree then
                try
                    Directory.Delete(tree, recursive = true)
                with _ ->
                    ()

    let private fixtureCheck root fixture files findings () : bool * string =
        let scan = scanFixture root fixture
        scan.Files = files && scan.Findings = findings, formatFindings scan.Findings

    let private captureCheck root fixture files requests findings () : bool * string =
        let scan = DeprecatedFieldGuard.scanCaptures (fixtureRoot root fixture)
        (scan.Files = files && scan.Requests = requests && scan.Findings = findings,
         sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings))

    let private listed path line message : DeprecatedFieldGuard.DeprecatedFinding =
        { Rule = "DEPRECATED.listed-field"; Path = path; Line = line; Message = message }

    let private captureBody line message : DeprecatedFieldGuard.DeprecatedFinding =
        { Rule = "DEPRECATED.capture-body"; Path = "requests-1.jsonl"; Line = line; Message = message }

    let private captureRecord line message : DeprecatedFieldGuard.DeprecatedFinding =
        { Rule = "DEPRECATED.capture-record"; Path = "requests-1.jsonl"; Line = line; Message = message }

    let private fileInvalid message : DeprecatedFieldGuard.DeprecatedFinding =
        { Rule = "DEPRECATED.file-invalid"; Path = chatRulePath; Line = 0; Message = message }

    let private noRequestsCheck root fixture =
        captureCheck root fixture 1 0
            [ { Rule = "DEPRECATED.no-requests"
                Path = MockCaptures.displayPath (fixtureRoot root fixture)
                Line = 0
                Message = "scanned no generative upstream requests, so the guard proved nothing" } ]

    let private noFilesCheck directory () : bool * string =
        let scan = DeprecatedFieldGuard.scanCaptures directory
        let expected : DeprecatedFieldGuard.DeprecatedFinding list =
            [ { Rule = "DEPRECATED.no-files"
                Path = MockCaptures.displayPath directory
                Line = 0
                Message = "scanned no files, so the guard proved nothing" } ]
        (scan.Files = 0 && scan.Requests = 0 && scan.Findings = expected,
         sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings))

    let private emptyFixtureCheck root () : bool * string =
        let findings = GuardRegistry.scanTree (fixtureRoot root "fail-empty") "deprecated-field-guard"
        let rules = findings |> List.map _.Rule
        List.contains "DEPRECATED.no-files" rules,
        (if rules.IsEmpty then "0 findings" else String.concat ", " (List.distinct rules))

    let private malformedRecordCheck root () : bool * string =
        let scan = DeprecatedFieldGuard.scanCaptures (fixtureRoot root "fail-capture-record")
        let matched =
            scan.Findings
            |> List.exists (fun finding ->
                finding.Rule = "DEPRECATED.capture-record"
                && finding.Path = "requests-1.jsonl"
                && finding.Line = 2)
        matched, sprintf "%d files, %d requests, %s" scan.Files scan.Requests (describe scan.Findings)

    let private oracleCheck root () : bool * string =
        let oracleFiles =
            [ "tests/Ghcp.CodecTests/Fixtures/CopilotChatWire/legacy.oracle.out.chat.json"
              "bench/scenarios/s1/upstream.chat.oracle.json" ]
        let scan = scanFixture root "pass"
        let files = Repo.treeFiles (fixtureRoot root "pass")
        let scanned = fixtureFilesFor root "pass" |> List.map snd
        let matched =
            List.forall (fun path -> List.contains path files && not (List.contains path scanned)) oracleFiles
            && scan.Files = scanned.Length && not scanned.IsEmpty && scan.Findings.IsEmpty
        matched, sprintf "%d oracle files, %d scanned files, %s" oracleFiles.Length scanned.Length (formatFindings scan.Findings)

    let private malformedListCheck root () : bool * string =
        let scan =
            DeprecatedFieldGuard.scanCapturesWith
                (Path.Combine(fixtureRoot root "lists", "L7-malformed.json"))
                (fixtureRoot root "fail-list-responses")

        let matched =
            scan.Files = 0 && scan.Requests = 0
            && match scan.Findings with
               | [ finding ] ->
                   finding.Rule = "DEPRECATED.list-invalid"
                   && finding.Path = ".harness/deprecated-fields.json"
                   && finding.Line = 0
                   && not (String.IsNullOrWhiteSpace finding.Message)
               | _ -> false

        matched, sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings)

    let private routeTargetCheck () : bool * string =
        let tree = Path.Combine(Path.GetTempPath(), "ghcp-deprecated-route-" + Guid.NewGuid().ToString("N"))

        try
            Directory.CreateDirectory tree |> ignore

            let targets =
                [ "/v2/chat/completions?redirect=/models", Some "chat"
                  "/v2/chat%2Fcompletions", None
                  "/v2/chat\\completions", None
                  "//v2/responses?redirect=/models", Some "responses"
                  "/responses/input_tokens?unused=1", Some "responses"
                  "/messages/input_tokens", None
                  "/v1/messages", Some "messages"
                  "/v1/Messages", None
                  "/v1/messages/", None
                  "/models?redirect=/responses", None
                  "/responses#fragment", None
                  "/responses ", None
                  "chat/completions", None
                  "/v2#literal/responses", Some "responses" ]

            let records =
                [ yield! targets |> List.map (fun (path, _) -> sprintf """{"path":%s,"body":"{"}""" (JsonSerializer.Serialize path))
                  yield """{"path":"/responses/input_tokens","method":"GET","body":""}"""
                  yield """{"path":"/responses/responses","method":"DELETE","body":""}""" ]

            // Check that a blank physical line still contributes to finding line numbers.
            File.WriteAllText(Path.Combine(tree, "requests-1.jsonl"), "\r\n" + String.concat "\r\n" records)
            let scan = DeprecatedFieldGuard.scanCaptures tree
            let expected =
                targets
                |> List.indexed
                |> List.choose (fun (index, (_, wire)) ->
                    wire |> Option.map (fun name -> captureBody (index + 2) (sprintf "a captured %s request body is not JSON" name)))

            (scan.Files = 1 && scan.Requests = 0 && scan.Findings = expected,
             sprintf "%d files, %d requests, %s" scan.Files scan.Requests (formatFindings scan.Findings))
        finally
            if Directory.Exists tree then
                Directory.Delete(tree, recursive = true)

    let cases initTempGitTree (root: string) : (string * Lazy<bool * string>) list =
        let check suffix run = "deprecated-field-guard." + suffix, lazy (run ())
        let listInvalid suffix name message = check suffix (listCase root name 0 0 [ expectedListInvalid message ])

        [ yield check "fail-capture"
              (captureCheck root "fail-capture" 2 2
                  [ listed "requests-1-00000000000000000000000000000001.jsonl" 1
                        "functions is on the chat deprecated-field list (chat-functions); action upgrade -> tools" ])
          yield check "fail-empty" (emptyFixtureCheck root)
          yield check "fail-capture-record" (malformedRecordCheck root)
          for ruleId, fixture, path, message in ruleCases do
              yield check ("fail-rule-" + ruleId) (fixtureCheck root fixture 1 [ listed path 0 message ])
          yield check "fail-two-fields"
              (fixtureCheck root "fail-two-fields" 1
                  [ listed chatRulePath 0 maxTokensMessage
                    listed chatRulePath 0
                        "messages[1].function_call is on the chat deprecated-field list (chat-message-function-call); action upgrade -> tool_calls[0]" ])
          yield check "fail-fixture-messages"
              (fixtureCheck root "fail-fixture-messages" 2
                  [ listed "tests/Ghcp.CodecTests/Fixtures/CopilotMessagesWire/legacy.out.messages.json" 0
                        "output_format is on the messages deprecated-field list (messages-output-format); action upgrade -> output_config.format" ])
          yield check "oracle-not-scanned" (oracleCheck root)
          yield listInvalid "list-entry-invalid" "L1-entry-no-action.json" "a chat entry has no id, path or action"
          yield listInvalid "list-wire-missing" "L2-wire-missing.json" "wires.messages is missing or is not an array"
          yield listInvalid "list-no-entries" "L3-all-empty.json" "the list has no entries, so no field was checked"
          yield check "list-responses-rule"
              (listCase root "L4-responses-rule.json" 1 1
                  [ listed "requests-1.jsonl" 1 "legacy is on the responses deprecated-field list (r); action 400" ])
          yield listInvalid "list-wires-not-object" "L5-wires-not-object.json" "wires is missing or is not an object"
          yield listInvalid "list-wire-not-array" "L6-wire-not-array.json" "wires.chat is missing or is not an array"
          yield listInvalid "list-blank-path" "L8-blank-path.json" "a chat entry has a blank id, path or action"
          yield listInvalid "list-invalid-action" "L9-invalid-action.json"
              "a chat entry has an invalid action 'ignore' (expected upgrade, drop+count or 400)"
          yield listInvalid "list-blank-id" "L10-blank-id.json" "a chat entry has a blank id, path or action"
          yield listInvalid "list-non-string-value" "L11-non-string-value.json" "a chat entry has a non-string value"
          yield listInvalid "list-non-string-mapping" "L12-non-string-mapping.json" "a chat entry has a non-string mapping"
          yield listInvalid "list-duplicate-id" "L13-duplicate-id.json" "the list repeats rule id 'c'"
          yield listInvalid "list-empty-wildcard-head" "L14-empty-wildcard-head.json" "a chat entry has a malformed path '[*]'"
          yield listInvalid "list-double-wildcard" "L15-double-wildcard.json" "a chat entry has a malformed path 'messages[*][*]'"
          yield listInvalid "list-indexed-wildcard" "L16-indexed-wildcard.json" "a chat entry has a malformed path 'messages[0].role'"
          yield listInvalid "list-duplicate-property" "L17-duplicate-wire-key.json" "the list repeats a property name"
          yield listInvalid "list-root-not-object" "L18-root-array.json" "the list root is not a JSON object"
          yield check "list-malformed" (malformedListCheck root)
          yield check "list-missing"
              (listCase root "does-not-exist.json" 0 0
                  [ { Rule = "DEPRECATED.list-missing"
                      Path = ".harness/deprecated-fields.json"
                      Line = 0
                      Message = "the per-wire deprecated-field list is missing, so no field was checked" } ])
          yield check "fail-bench-scenario"
              (fixtureCheck root "fail-bench-scenario" 1 [ listed "bench/scenarios/s9/upstream.chat.json" 0 maxTokensMessage ])
          yield check "fail-fixture-responses"
               (fixtureCheck root "fail-fixture-responses" 1
                   [ listed responsesRulePath 0 "reasoning.generate_summary is on the responses deprecated-field list (responses-generate-summary); action upgrade -> reasoning.summary"
                     listed responsesRulePath 0 "prompt_cache_retention is on the responses deprecated-field list (responses-prompt-cache-retention); action drop+count -> lossy_field_ignored:prompt_cache_retention"
                     listed responsesRulePath 0 "prompt is on the responses deprecated-field list (responses-prompt); action 400"
                     listed responsesRulePath 0 "tools[0].connector_id is on the responses deprecated-field list (responses-mcp-connector-id); action 400" ])
          yield check "fail-file-invalid"
              (fixtureCheck root "fail-file-invalid" 1 [ fileInvalid "expected-upstream file is not a JSON document" ])
          yield check "fail-capture-mixed"
              (captureCheck root "fail-capture-mixed" 2 4
                  [ listed "nested/suite/requests-2.jsonl" 1 maxTokensMessage
                    listed "requests-1.jsonl" 1 maxTokensMessage
                    captureBody 4 "a chat request was captured without a body, so it could not be checked"
                    captureBody 5 "a captured chat request body is not JSON" ])
          yield check "fail-capture-empty" (noFilesCheck (fixtureRoot root "fail-empty"))
          yield check "fail-capture-missing-dir" (noFilesCheck (Path.Combine(fixtureRoot root "fail-empty", "no-such-directory")))
          yield check "fail-capture-messages" (captureCheck root "fail-capture-messages" 1 1 [])
          yield check "fail-capture-null-body"
              (captureCheck root "fail-capture-null-body" 1 0
                  [ captureBody 1 "a captured chat request body is not a valid JSON object: the JSON root is null, not an object" ])
          yield check "fail-capture-duplicate-key"
              (captureCheck root "fail-capture-duplicate-key" 1 0
                  [ captureBody 1 "a captured chat request body is not a valid JSON object: the JSON document repeats a property name" ])
          yield check "fail-fixture-duplicate-key"
              (fixtureCheck root "fail-fixture-duplicate-key" 1
                  [ fileInvalid "expected-upstream file is not a valid JSON object: the JSON document repeats a property name" ])
          yield check "fail-fixture-non-object"
              (fixtureCheck root "fail-fixture-non-object" 1
                  [ fileInvalid "expected-upstream file is not a valid JSON object: the JSON root is array, not an object" ])
          yield check "fail-capture-empty-file" (noRequestsCheck root "fail-capture-empty-file")
          yield check "fail-capture-non-generative" (noRequestsCheck root "fail-capture-non-generative")
          yield check "fail-capture-missing-path"
              (captureCheck root "fail-capture-missing-path" 1 0
                  [ captureRecord 1 "a captured record has no string path, so it could not be checked"
                    captureRecord 2 "a captured record has no string path, so it could not be checked" ])
          yield check "capture-route-target" routeTargetCheck
          yield! SelfTestDeprecatedExtra.cases initTempGitTree root
          yield check "captures-coverage" coverageCase
          yield check "captures-scoped" scopedCase
          yield check "list-outside-repo" listOutsideRepoCase
          yield check "must-fail-plant" (fun () -> mustFailPlantCase initTempGitTree root) ]
