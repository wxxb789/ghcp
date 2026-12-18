namespace Ghcp.Harness

module TestEgress =

    open System
    open System.IO
    open System.Text.Json

    type CheckOutcome =
        { Passed: bool
          Detail: string
          Lines: string list }

    type ReportViolation =
        { Test: string
          Kind: string
          Transport: string
          Address: string
          Port: int
          Name: string
          Error: string
          ElapsedMs: float }

    type ReportSummary =
        { File: string
          Assembly: string
          SelfCheck: string
          Connects: int
          Loopbacks: int
          Dns: int
          Pending: int
          Violations: ReportViolation list }

    type private CanaryCase =
        { Name: string
          Passed: bool
          Detail: string }

    type private Invocation =
        { Class: string
          Directory: string
          ExitCode: int
          Output: string
          Reports: ReportSummary list
          ReportCount: int
          ReportError: string option }

    [<Literal>]
    let private CanaryProject = "tests/Ghcp.TestEgress.Canary/Ghcp.TestEgress.Canary.csproj"

    [<Literal>]
    let private CanaryNamespace = "Ghcp.TestEgress.Canary"

    [<Literal>]
    let private ExpectDeniedVariable = "GHCP_TEST_EGRESS_EXPECT_DENIED"

    let private testNetMethods =
        [ "RawSocketConnectFails"; "TcpClientConnectFails"; "HttpClientConnectFails" ]

    let private loopbackClass = "LoopbackCanaryTests"
    let private testNetClass = "TestNetCanaryTests"
    let private pendingClass = "PendingCanaryTests"
    let private reverseDnsClass = "ReverseDnsCanaryTests"
    let private tamperBlindClass = "TamperBlindCanaryTests"
    let private earlyFinishClass = "EarlyFinishCanaryTests"
    let private lifecycleApiClass = "LifecycleApiCanaryTests"
    let private postSealStartClass = "PostSealStartCanaryTests"
    let private postSealLoopbackClass = "PostSealLoopbackCanaryTests"
    let private postSealInFlightClass = "PostSealInFlightCanaryTests"
    let private sessionSealClass = "SessionSealCanaryTests"
    let private resultOverrideClass = "ResultOverrideCanaryTests"

    let private canaryClasses =
        [ loopbackClass
          testNetClass
          pendingClass
          tamperBlindClass
          earlyFinishClass
          lifecycleApiClass
          postSealStartClass
          postSealLoopbackClass
          postSealInFlightClass
          sessionSealClass
          resultOverrideClass ]

    let private pendingMethod = "ConnectActivityIsNeverStopped"
    let private earlyFinishMethod = "EndSessionEarlyCannotHideViolation"
    let private postSealStartMethod = "ConnectAfterSealFailsTheProcess"
    let private postSealInFlightMethod = "ConnectAfterSealThatNeverStopsFailsTheProcess"
    let private sessionSealMethod = "AfterSessionRefusesToSealEarly"
    let private resultOverrideMethod = "OverriddenResultCannotHideViolation"
    let private reverseDnsMethod = "ReverseLookupFails"
    let private postSealLoopbackMarker = "post-seal-loopback.txt"

    /// Denied mode comes from the flag or the environment the `egress-deny` job sets.
    let isDeniedMode () : bool =
        Environment.GetEnvironmentVariable ExpectDeniedVariable = "1"

    let private stringOf (element: JsonElement) (name: string) : string =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.String -> Option.ofObj (value.GetString()) |> Option.defaultValue ""
        | _ -> ""

    let private intOf (element: JsonElement) (name: string) : int =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.Number ->
            let ok, parsed = value.TryGetInt32()
            if ok then parsed else 0
        | _ -> 0

    let private floatOf (element: JsonElement) (name: string) : float =
        match element.TryGetProperty name with
        | true, value when value.ValueKind = JsonValueKind.Number ->
            let ok, parsed = value.TryGetDouble()
            if ok then parsed else 0.0
        | _ -> 0.0

    let private violationOf (element: JsonElement) : ReportViolation =
        { Test = stringOf element "test"
          Kind = stringOf element "kind"
          Transport = stringOf element "transport"
          Address = stringOf element "address"
          Port = intOf element "port"
          Name = stringOf element "name"
          Error = stringOf element "error"
          ElapsedMs = floatOf element "elapsed_ms" }

    let private summaryOf (path: string) (root: JsonElement) : ReportSummary =
        { File = Path.GetFileName path
          Assembly = stringOf root "assembly"
          SelfCheck = stringOf root "self_check"
          Connects = intOf root "connects_total"
          Loopbacks = intOf root "loopback_connects"
          Dns = intOf root "dns_lookups"
          Pending = intOf root "pending_connects"
          Violations =
            match root.TryGetProperty "violations" with
            | true, array when array.ValueKind = JsonValueKind.Array ->
                [ for item in array.EnumerateArray() -> violationOf item ]
            | _ -> [] }

    let violationLine (violation: ReportViolation) : string =
        let target =
            match violation.Kind with
            | "pending" -> "unknown, never completed"
            | "dns" -> "dns " + violation.Name
            | _ -> violation.Transport + " " + violation.Address + ":" + string violation.Port

        let suffix = if violation.Error = "" then "" else " (" + violation.Error + ")"
        sprintf "EGRESS %s -> %s%s" violation.Test target suffix

    let private parseReport (path: string) (text: string) : Result<ReportSummary, string> =
        try
            use document = JsonDocument.Parse text
            Ok(summaryOf path document.RootElement)
        with ex ->
            Error(sprintf "%s: %s" (Path.GetFileName path) ex.Message)

    /// Exactly one report; a missing report is "the detector did not load". Violations fail the evaluation.
    let evaluateReports (files: (string * string) list) : Result<ReportSummary, string> =
        match files with
        | [] -> Error "egress detector not loaded: no report"
        | [ (path, text) ] ->
            match parseReport path text with
            | Error message -> Error message
            | Ok summary ->
                if summary.SelfCheck <> "passed" then
                    Error(sprintf "%s: self_check %s" summary.File summary.SelfCheck)
                elif not summary.Violations.IsEmpty then
                    Error(sprintf "%s: %s" summary.File (summary.Violations |> List.map violationLine |> String.concat "; "))
                else
                    Ok summary
        | files ->
            Error(
                sprintf
                    "egress reports: expected exactly one, found %d (%s)"
                    files.Length
                    (files |> List.map (fun (path, _) -> Path.GetFileName path) |> String.concat ", ")
            )

    let private reportTexts (directory: string) : (string * string) list =
        if not (Directory.Exists directory) then
            []
        else
            Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            |> Seq.sort
            |> Seq.map (fun path -> path, File.ReadAllText path)
            |> Seq.toList

    let private readReports (directory: string) : int * Result<ReportSummary list, string> =
        let files = reportTexts directory

        let parsed =
            try
                files
                |> List.map (fun (path, text) ->
                    use document = JsonDocument.Parse text
                    summaryOf path document.RootElement)
                |> Ok
            with ex ->
                Error ex.Message

        files.Length, parsed

    let evaluateDirectory (directory: string) : Result<ReportSummary, string> =
        evaluateReports (reportTexts directory)

    /// The per-suite line `test` and `test --aot` print for every suite process.
    let checkSuiteReport (directory: string) : Result<string, string> =
        evaluateDirectory directory
        |> Result.map (fun summary ->
            sprintf
                "egress: %d violations, %d loopback connects, %d pending, self-check passed"
                summary.Violations.Length
                summary.Loopbacks
                summary.Pending)

    let private canaryEnvironment (directory: string) (denied: bool) : (string * string option) list =
        [ "GHCP_TEST_EGRESS_DIR", Some directory
          "DOTNET_CLI_TELEMETRY_OPTOUT", Some "1"
          "TESTINGPLATFORM_TELEMETRY_OPTOUT", Some "1" ]
        @ (if denied then [ (ExpectDeniedVariable, Some "1") ] else [])

    let private filter (className: string) : string = sprintf "/*/%s/%s/*" CanaryNamespace className

    let private invocationOf (className: string) (directory: string) (result: Proc.ProcessResult) : Invocation =
        let count, reports = readReports directory

        { Class = className
          Directory = directory
          ExitCode = result.ExitCode
          Output = Output.combined result.Stdout result.Stderr
          Reports = (match reports with Ok value -> value | Error _ -> [])
          ReportCount = count
          ReportError = (match reports with Error message -> Some message | Ok _ -> None) }

    let private invokeJit (root: string) (runDirectory: string) (denied: bool) (className: string) : Invocation =
        let directory = Path.Combine(runDirectory, "jit", className)
        Directory.CreateDirectory directory |> ignore

        try
            let result =
                Proc.runCapture
                    root
                    (canaryEnvironment directory denied)
                    (Some(TimeSpan.FromMinutes 20.0))
                    "dotnet"
                    [ "test"
                      CanaryProject
                      "-c"
                      "Release"
                      "-p:RestoreLockedMode=true"
                      "--"
                      "--treenode-filter"
                      filter className ]

            invocationOf className directory result
        with ex ->
            { Class = className
              Directory = directory
              ExitCode = -1
              Output = ex.Message
              Reports = []
              ReportCount = 0
              ReportError = Some ex.Message }

    let private invokeAot
        (runDirectory: string)
        (aotDirectory: string)
        (denied: bool)
        (className: string)
        : Invocation =
        let directory = Path.Combine(runDirectory, "aot", className)
        Directory.CreateDirectory directory |> ignore
        let executable = Path.Combine(aotDirectory, "Ghcp.TestEgress.Canary" + Host.executableSuffix())

        try
            let result =
                Proc.runCapture
                    aotDirectory
                    (canaryEnvironment directory denied)
                    (Some(TimeSpan.FromMinutes 20.0))
                    executable
                    [ "--treenode-filter"; filter className ]

            invocationOf className directory result
        with ex ->
            { Class = className
              Directory = directory
              ExitCode = -1
              Output = ex.Message
              Reports = []
              ReportCount = 0
              ReportError = Some ex.Message }

    let private violationsOf (invocation: Invocation) : ReportViolation list =
        invocation.Reports |> List.collect (fun report -> report.Violations)

    let private selfCheckPassed (invocation: Invocation) : bool =
        invocation.ReportError.IsNone
        && not invocation.Reports.IsEmpty
        && invocation.Reports |> List.forall (fun report -> report.SelfCheck = "passed")

    let private identity (className: string) (methodName: string) : string =
        sprintf "%s.%s.%s" CanaryNamespace className methodName

    let private printed (invocation: Invocation) (className: string) (methodName: string) (target: string) : bool =
        let line = sprintf "EGRESS %s -> %s" (identity className methodName) target
        invocation.Output.Contains(line, StringComparison.Ordinal)

    let private judge (prefix: string) (name: string) (passed: bool) (detail: string) : CanaryCase =
        { Name = prefix + "." + name
          Passed = passed
          Detail = detail }

    let private loopbackCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let violations = violationsOf invocation
        let loopbacks = invocation.Reports |> List.sumBy (fun report -> report.Loopbacks)

        [ judge
              prefix
              "loopback-clean"
              (invocation.ExitCode = 0
               && invocation.ReportError.IsNone
               && violations.IsEmpty
               && loopbacks >= 2
               && selfCheckPassed invocation)
              (sprintf "exit %d, %d loopback connects, %d violations" invocation.ExitCode loopbacks violations.Length) ]

    let private testNetCases (prefix: string) (invocation: Invocation) (denied: bool) : CanaryCase list =
        let atTarget =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "connect" && violation.Address = "192.0.2.1" && violation.Port = 9)

        let identities = testNetMethods |> List.map (identity testNetClass)

        let attributed =
            identities
            |> List.filter (fun name -> atTarget |> List.exists (fun violation -> violation.Test = name))

        let printedLines =
            testNetMethods
            |> List.filter (fun methodName -> printed invocation testNetClass methodName "tcp 192.0.2.1:9")

        let totals = DotNet.summaryTotals (Output.nonEmptyLines invocation.Output)

        // The session-end hook fails the run on every recorded violation too, so TUnit's summary adds
        // one session entry to the three failing tests.
        let failedExactly = totals = Some(4, 4)

        let deniedFast =
            atTarget
            |> List.forall (fun violation -> violation.Error = "network_unreachable" && violation.ElapsedMs < 1000.0)

        let deniedErrors = atTarget |> List.map (fun violation -> violation.Error) |> List.distinct |> String.concat ","

        let slowest =
            atTarget |> List.map (fun violation -> violation.ElapsedMs) |> List.fold max 0.0

        [ yield
              judge
                  prefix
                  "testnet-flagged"
                  (invocation.ExitCode = 10 && atTarget.Length = 3)
                  (sprintf "exit %d, %d connect violations at 192.0.2.1:9" invocation.ExitCode atTarget.Length)
          yield
              judge
                  prefix
                  "testnet-attributed"
                  (attributed.Length = 3 && printedLines.Length = 3)
                  (sprintf "%d/3 attributed, %d/3 EGRESS lines" attributed.Length printedLines.Length)
          yield
              judge
                  prefix
                  "testnet-test-failed"
                  (failedExactly && printedLines.Length = 3)
                  (sprintf "summary %A, %d/3 EGRESS lines" totals printedLines.Length)
          if denied then
              yield
                  judge
                      prefix
                      "denied-fast"
                      (atTarget.Length = 3 && deniedFast)
                      (sprintf "%d violations, errors [%s], slowest %.1f ms" atTarget.Length deniedErrors slowest) ]

    let private pendingCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let pending =
            violationsOf invocation |> List.filter (fun violation -> violation.Kind = "pending")

        let correct =
            pending
            |> List.filter (fun violation ->
                violation.Test = identity pendingClass pendingMethod
                && violation.Address = "unknown, never completed")

        [ judge
              prefix
              "pending-flagged"
              (invocation.ExitCode = 10
               && pending.Length = 1
               && correct.Length = 1
               && printed invocation pendingClass pendingMethod "pending unknown, never completed")
              (sprintf "exit %d, %d pending, %d attributed" invocation.ExitCode pending.Length correct.Length) ]

    let private reportCases (prefix: string) (failing: Invocation list) : CanaryCase list =
        let counts = failing |> List.map (fun invocation -> invocation.ReportCount) |> List.map string

        [ judge
              prefix
              "report-on-failure"
              (failing
               |> List.forall (fun invocation -> invocation.ReportError.IsNone && invocation.ReportCount = 1))
              (sprintf "reports [%s]" (String.concat "," counts)) ]

    let private selfCheckCases (prefix: string) (all: Invocation list) : CanaryCase list =
        let total = all |> List.sumBy (fun invocation -> invocation.ReportCount)
        let passed = all |> List.filter selfCheckPassed |> List.length

        [ judge
              prefix
              "self-check"
              (all |> List.forall selfCheckPassed)
              (sprintf "%d/%d reports passed, %d reports" passed all.Length total) ]

    let private reversedDnsCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let dns =
            violationsOf invocation |> List.filter (fun violation -> violation.Kind = "dns")

        let named =
            dns
            |> List.filter (fun violation ->
                violation.Name = "192.0.2.1" && violation.Test = identity reverseDnsClass reverseDnsMethod)

        let names = dns |> List.map (fun violation -> violation.Name) |> String.concat ","
        let reported = printed invocation reverseDnsClass reverseDnsMethod "dns 192.0.2.1"

        [ judge
              prefix
              "reverse-dns-flagged"
              (invocation.ExitCode <> 0 && named.Length >= 1 && reported)
              (sprintf "exit %d, %d dns violations [%s]" invocation.ExitCode dns.Length names) ]

    let private blindnessCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let blind = invocation.Output.Contains("egress detector blind", StringComparison.Ordinal)

        let failedSelfCheck =
            invocation.ReportError.IsNone
            && invocation.ReportCount = 1
            && invocation.Reports |> List.forall (fun report -> report.SelfCheck = "failed")

        [ judge
              prefix
              "tamper-blind-fails"
              (invocation.ExitCode <> 0 && blind && failedSelfCheck)
              (sprintf
                  "exit %d, blind message %b, self_check failed %b, %d reports"
                  invocation.ExitCode
                  blind
                  failedSelfCheck
                  invocation.ReportCount) ]

    let private earlyFinishCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let reported = printed invocation earlyFinishClass earlyFinishMethod "pending unknown, never completed"

        let pendingDuringSelfCheck =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "pending"
                && violation.Test = identity earlyFinishClass earlyFinishMethod
                && violation.Address = "unknown, never completed")

        let totals = DotNet.summaryTotals (Output.nonEmptyLines invocation.Output)

        // The pending violation fails this test through the framework hook, and the session-end hook fails
        // the run on the same record, so TUnit's summary carries the test and one session entry.
        let failedExactly = totals = Some(2, 2)

        [ judge
              prefix
              "early-finish-flagged"
              (invocation.ExitCode = 10
               && reported
               && pendingDuringSelfCheck.Length = 1
               && failedExactly
               && invocation.ReportError.IsNone
               && invocation.ReportCount = 1)
              (sprintf
                  "exit %d, EGRESS line %b, %d pending in report, summary %A, %d reports"
                  invocation.ExitCode
                  reported
                  pendingDuringSelfCheck.Length
                  totals
                  invocation.ReportCount) ]

    let private lifecycleApiCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        [ judge
              prefix
              "lifecycle-api-internal"
              (invocation.ExitCode = 0 && selfCheckPassed invocation)
              (sprintf "exit %d, %d reports" invocation.ExitCode invocation.ReportCount) ]

    let private postSealCases
        (prefix: string)
        (start: Invocation)
        (loopback: Invocation)
        (marker: string option)
        : CanaryCase list =
        let started =
            printed start postSealStartClass postSealStartMethod "tcp 192.0.2.1:9"

        let afterSeal = start.Output.Contains("after session seal", StringComparison.Ordinal)
        let loopbackClean =
            loopback.ExitCode = 0
            && selfCheckPassed loopback
            && loopback.ReportCount = 1
            && (violationsOf loopback).IsEmpty

        [ judge
              prefix
              "post-seal-start-fails"
              (start.ExitCode <> 0
               && started
               && afterSeal
               && start.ReportError.IsNone
               && start.ReportCount = 1)
              (sprintf
                  "exit %d, EGRESS line %b, after-seal message %b, %d reports"
                  start.ExitCode
                  started
                  afterSeal
                  start.ReportCount)
          judge
              prefix
              "post-seal-loopback-clean"
              (loopbackClean && marker = Some "ran")
              (sprintf
                  "exit %d, %d violations, marker %A, %d reports"
                  loopback.ExitCode
                  (violationsOf loopback).Length
                  marker
                  loopback.ReportCount) ]

    let private postSealInFlightCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let reported =
            printed invocation postSealInFlightClass postSealInFlightMethod "tcp 192.0.2.1:9"

        let neverCompleted =
            invocation.Output.Contains("after session seal, never completed", StringComparison.Ordinal)

        [ judge
              prefix
              "post-seal-inflight-fails"
              (invocation.ExitCode <> 0
               && reported
               && neverCompleted
               && selfCheckPassed invocation
               && invocation.ReportCount = 1)
              (sprintf
                  "exit %d, EGRESS line %b, never-completed message %b, %d reports"
                  invocation.ExitCode
                  reported
                  neverCompleted
                  invocation.ReportCount) ]

    let private sessionSealCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let reported =
            printed invocation sessionSealClass sessionSealMethod "pending unknown, never completed"

        let pending =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "pending"
                && violation.Test = identity sessionSealClass sessionSealMethod
                && violation.Address = "unknown, never completed")

        // The body passes (its manual call throws and is caught); the session-end entry is the failure.
        let totals = DotNet.summaryTotals (Output.nonEmptyLines invocation.Output)

        [ judge
              prefix
              "session-seal-refused"
              (invocation.ExitCode = 10
               && reported
               && pending.Length = 1
               && totals = Some(2, 1)
               && selfCheckPassed invocation
               && invocation.ReportCount = 1)
              (sprintf
                  "exit %d, EGRESS line %b, %d pending in report, summary %A, %d reports"
                  invocation.ExitCode
                  reported
                  pending.Length
                  totals
                  invocation.ReportCount) ]

    let private resultOverrideCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let atTarget =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "connect"
                && violation.Test = identity resultOverrideClass resultOverrideMethod
                && violation.Address = "192.0.2.1"
                && violation.Port = 9)

        let reported = printed invocation resultOverrideClass resultOverrideMethod "tcp 192.0.2.1:9"
        let totals = DotNet.summaryTotals (Output.nonEmptyLines invocation.Output)

        // The override keeps the test result green; only the session-end entry fails the run.
        [ judge
              prefix
              "result-override-flagged"
              (invocation.ExitCode = 10
               && reported
               && atTarget.Length = 1
               && totals = Some(2, 1)
               && selfCheckPassed invocation
               && invocation.ReportCount = 1)
              (sprintf
                  "exit %d, %d violations, summary %A, %d reports"
                  invocation.ExitCode
                  atTarget.Length
                  totals
                  invocation.ReportCount) ]

    let private evaluateMode (mode: string) (invocations: Invocation list) (denied: bool) : CanaryCase list =
        let prefix = "egress." + mode

        let find (className: string) : Invocation =
            invocations |> List.tryFind (fun invocation -> invocation.Class = className) |> Option.get

        let testNet = find testNetClass
        let pending = find pendingClass
        let blind = find tamperBlindClass
        let earlyFinish = find earlyFinishClass
        let lifecycle = find lifecycleApiClass
        let postSealStart = find postSealStartClass
        let postSealLoopback = find postSealLoopbackClass
        let postSealInFlight = find postSealInFlightClass
        let sessionSeal = find sessionSealClass
        let resultOverride = find resultOverrideClass
        let reverseDns = if denied then Some(find reverseDnsClass) else None

        let failing =
            [ testNet
              pending
              blind
              earlyFinish
              postSealStart
              postSealInFlight
              sessionSeal
              resultOverride ]
            @ Option.toList reverseDns

        let healthy =
            [ find loopbackClass
              testNet
              pending
              earlyFinish
              lifecycle
              postSealLoopback
              postSealInFlight
              sessionSeal
              resultOverride ]
            @ Option.toList reverseDns

        let markerPath = Path.Combine(postSealLoopback.Directory, postSealLoopbackMarker)

        let marker =
            if File.Exists markerPath then
                Some(File.ReadAllText markerPath)
            else
                None

        [ yield! loopbackCases prefix (find loopbackClass)
          yield! testNetCases prefix testNet denied
          yield! pendingCases prefix pending
          yield! blindnessCases prefix blind
          yield! earlyFinishCases prefix earlyFinish
          yield! postSealCases prefix postSealStart postSealLoopback marker
          yield! postSealInFlightCases prefix postSealInFlight
          yield! sessionSealCases prefix sessionSeal
          yield! resultOverrideCases prefix resultOverride
          yield! lifecycleApiCases prefix lifecycle
          yield! reportCases prefix failing
          yield! selfCheckCases prefix healthy
          if denied then
              yield! reversedDnsCases prefix (find reverseDnsClass) ]

    let private failure (label: string) (result: Proc.ProcessResult) : CheckOutcome =
        let detail = sprintf "%s exited %d" label result.ExitCode

        { Passed = false
          Detail = detail
          Lines =
            [ sprintf "FAIL egress.%s (%s)" label detail ]
            @ (Output.failLines (Output.combined result.Stdout result.Stderr)) }

    /// Runs the canary suite JIT, then NativeAOT for the host RID, and judges the reports and the output.
    let run (root: string) (rid: string) (denied: bool) : CheckOutcome =
        let runDirectory = Path.Combine(root, "artifacts", "test-egress", "canary", rid)

        if Directory.Exists runDirectory then
            Directory.Delete(runDirectory, recursive = true)

        Directory.CreateDirectory runDirectory |> ignore

        let restore = DotNet.restore root

        if restore.ExitCode <> 0 then
            failure "restore" restore
        else
            let classes = if denied then canaryClasses @ [ reverseDnsClass ] else canaryClasses
            let jit = classes |> List.map (invokeJit root runDirectory denied)
            let aotDirectory = Path.Combine(root, "artifacts", "test-egress-canary", rid)

            if Directory.Exists aotDirectory then
                Directory.Delete(aotDirectory, recursive = true)

            Directory.CreateDirectory aotDirectory |> ignore

            let publish = DotNet.publishAotTests root CanaryProject rid aotDirectory

            if publish.ExitCode <> 0 then
                failure "publish" publish
            else
                let aot = classes |> List.map (invokeAot runDirectory aotDirectory denied)

                let cases =
                    [ yield! evaluateMode "jit" jit denied
                      yield! evaluateMode "aot" aot denied ]

                let failed = cases |> List.filter (fun case -> not case.Passed)

                { Passed = failed.IsEmpty
                  Detail =
                    if failed.IsEmpty then
                        sprintf
                            "%d cases, 0 failed (%s)"
                            cases.Length
                            (if denied then "denied mode" else "default mode")
                    else
                        sprintf
                            "%d cases, %d failed (%s): %s"
                            cases.Length
                            failed.Length
                            (if denied then "denied mode" else "default mode")
                            (failed
                             |> List.map (fun case -> sprintf "%s (%s)" case.Name case.Detail)
                             |> String.concat "; ")
                  Lines =
                    cases
                    |> List.map (fun case ->
                        sprintf "%s %s (%s)" (if case.Passed then "PASS" else "FAIL") case.Name case.Detail) }
