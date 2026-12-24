namespace Ghcp.Harness

module TestEgress =

    open System
    open System.IO
    open EgressReports

    type CheckOutcome =
        { Passed: bool
          Detail: string
          Lines: string list }

    type private CanaryCase =
        { Name: string
          Passed: bool
          Detail: string }

    type private Invocation =
        { Class: string
          Directory: string
          ExitCode: int
          Stderr: string
          Reports: ReportSummary list
          ReportCount: int
          ReportError: string option
          Trx: Result<TestTrx.TrxSummary, string> }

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

    let evaluateDirectory = EgressReports.evaluateDirectory

    let checkSuiteReport = EgressReports.checkSuiteReport

    let private canaryEnvironment (directory: string) (denied: bool) : (string * string option) list =
        [ "GHCP_TEST_EGRESS_DIR", Some directory
          "DOTNET_CLI_TELEMETRY_OPTOUT", Some "1"
          "TESTINGPLATFORM_TELEMETRY_OPTOUT", Some "1" ]
        @ (if denied then [ (ExpectDeniedVariable, Some "1") ] else [])

    let private filter (className: string) : string = sprintf "/*/%s/%s/*" CanaryNamespace className

    let private invocationOf
        (className: string)
        (directory: string)
        (resultsDirectory: string)
        (result: Proc.ProcessResult)
        : Invocation =
        let count, reports = readReports directory

        { Class = className
          Directory = directory
          ExitCode = result.ExitCode
          Stderr = result.Stderr
          Reports = (match reports with Ok value -> value | Error _ -> [])
          ReportCount = count
          ReportError = (match reports with Error message -> Some message | Ok _ -> None)
          Trx = TestTrx.read (Path.Combine(resultsDirectory, className + ".trx")) }

    let private invokeJit
        (runDirectory: string)
        (jitDirectory: string)
        (resultsDirectory: string)
        (denied: bool)
        (className: string)
        : Invocation =
        let directory = Path.Combine(runDirectory, "jit", className)
        Directory.CreateDirectory directory |> ignore
        Directory.CreateDirectory resultsDirectory |> ignore
        let artifact = Path.Combine(jitDirectory, "Ghcp.TestEgress.Canary.dll")

        try
            let result =
                Proc.runCapture
                    jitDirectory
                    (canaryEnvironment directory denied)
                    (Some(TimeSpan.FromMinutes 20.0))
                    "dotnet"
                    [ artifact
                      "--treenode-filter"
                      filter className
                      "--report-trx"
                      "--report-trx-filename"
                      className + ".trx"
                      "--results-directory"
                      resultsDirectory ]

            invocationOf className directory resultsDirectory result
        with ex ->
            { Class = className
              Directory = directory
              ExitCode = -1
              Stderr = ""
              Reports = []
              ReportCount = 0
              ReportError = Some ex.Message
              Trx = Error ex.Message }

    let private invokeAot
        (root: string)
        (runDirectory: string)
        (aotDirectory: string)
        (resultsDirectory: string)
        (denied: bool)
        (className: string)
        : Invocation =
        let directory = Path.Combine(runDirectory, "aot", className)
        Directory.CreateDirectory directory |> ignore
        Directory.CreateDirectory resultsDirectory |> ignore
        let artifact = Path.Combine(aotDirectory, "Ghcp.TestEgress.Canary" + Host.executableSuffix())

        try
            let result =
                Proc.runCapture
                    aotDirectory
                    (canaryEnvironment directory denied)
                    (Some(TimeSpan.FromMinutes 20.0))
                    (Proc.publishedExecutable root artifact)
                    [ "--treenode-filter"
                      filter className
                      "--report-trx"
                      "--report-trx-filename"
                      className + ".trx"
                      "--results-directory"
                      resultsDirectory ]

            invocationOf className directory resultsDirectory result
        with ex ->
            { Class = className
              Directory = directory
              ExitCode = -1
              Stderr = ""
              Reports = []
              ReportCount = 0
              ReportError = Some ex.Message
              Trx = Error ex.Message }

    let private violationsOf (invocation: Invocation) : ReportViolation list =
        invocation.Reports |> List.collect (fun report -> report.Violations)

    let private sealViolationsOf (invocation: Invocation) : SealViolation list =
        invocation.Reports |> List.collect (fun report -> report.SealViolations)

    let private trxTotals (invocation: Invocation) : (int * int) option =
        match invocation.Trx with
        | Ok summary -> Some(summary.Total, summary.Failed)
        | Error _ -> None

    let private selfCheckPassed (invocation: Invocation) : bool =
        invocation.ReportError.IsNone
        && not invocation.Reports.IsEmpty
        && invocation.Reports |> List.forall (fun report -> report.SelfCheck = "passed" && not report.Blind)

    let private identity (className: string) (methodName: string) : string =
        sprintf "%s.%s.%s" CanaryNamespace className methodName

    let private printedExactly (expected: string list) (invocation: Invocation) : bool =
        match invocation.Reports with
        | [ report ] -> report.Printed = expected
        | _ -> false

    let private printedToStderr (expectedLine: string) (reason: string) (invocation: Invocation) : bool =
        // The one detector stderr line is data, not a pattern: require whole-line equality before
        // the runtime's FailFast diagnostic, which is not written by the detector.
        printedExactly [ expectedLine ] invocation
        && (let runtimeHeader = "Process terminated. " + expectedLine + reason
            let detectorLines =
                Output.nonEmptyLines invocation.Stderr
                |> Array.takeWhile (fun line -> line <> "Process terminated." && line <> runtimeHeader)

            detectorLines = [| expectedLine |])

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
               && printedExactly [] invocation
               && loopbacks >= 2
               && selfCheckPassed invocation)
              (sprintf "exit %d, %d loopback connects, %d violations" invocation.ExitCode loopbacks violations.Length) ]

    let private testNetCases (prefix: string) (invocation: Invocation) (denied: bool) : CanaryCase list =
        let atTarget =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "connect"
                && violation.Transport = "tcp"
                && violation.Address = "192.0.2.1"
                && violation.Port = 9)

        let identities = testNetMethods |> List.map (identity testNetClass)

        let attributed =
            identities
            |> List.filter (fun name -> atTarget |> List.exists (fun violation -> violation.Test = name))

        let totals = trxTotals invocation
        let silent = printedExactly [] invocation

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
                  (attributed.Length = 3)
                  (sprintf "%d/3 attributed" attributed.Length)
          yield
              judge
                  prefix
                  "testnet-test-failed"
                  (failedExactly && silent)
                  (sprintf "summary %A, no direct stderr lines in report %b" totals silent)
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
               && printedExactly [] invocation)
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
        [ judge
              prefix
              "reverse-dns-flagged"
              (invocation.ExitCode <> 0 && named.Length >= 1 && printedExactly [] invocation)
              (sprintf "exit %d, %d dns violations [%s]" invocation.ExitCode dns.Length names) ]

    let private blindnessCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let blind = invocation.Reports |> List.exists (fun report -> report.Blind)

        let failedSelfCheck =
            invocation.ReportError.IsNone
            && invocation.ReportCount = 1
            && invocation.Reports |> List.forall (fun report -> report.SelfCheck = "failed")

        [ judge
              prefix
              "tamper-blind-fails"
              (invocation.ExitCode <> 0 && blind && failedSelfCheck && printedExactly [] invocation)
              (sprintf
                  "exit %d, blind message %b, self_check failed %b, %d reports"
                  invocation.ExitCode
                  blind
                  failedSelfCheck
                  invocation.ReportCount) ]

    let private earlyFinishCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let silent = printedExactly [] invocation

        let pendingDuringSelfCheck =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "pending"
                && violation.Test = identity earlyFinishClass earlyFinishMethod
                && violation.Address = "unknown, never completed")

        let totals = trxTotals invocation

        // The pending violation fails this test through the framework hook, and the session-end hook fails
        // the run on the same record, so TUnit's summary carries the test and one session entry.
        let failedExactly = totals = Some(2, 2)

        [ judge
              prefix
              "early-finish-flagged"
              (invocation.ExitCode = 10
               && silent
               && pendingDuringSelfCheck.Length = 1
               && failedExactly
               && invocation.ReportError.IsNone
               && invocation.ReportCount = 1)
              (sprintf
                  "exit %d, no direct stderr lines in report %b, %d pending in report, summary %A, %d reports"
                  invocation.ExitCode
                  silent
                  pendingDuringSelfCheck.Length
                  totals
                  invocation.ReportCount) ]

    let private lifecycleApiCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        [ judge
              prefix
              "lifecycle-api-internal"
              (invocation.ExitCode = 0 && selfCheckPassed invocation && printedExactly [] invocation)
              (sprintf "exit %d, %d reports" invocation.ExitCode invocation.ReportCount) ]

    let private postSealCases
        (prefix: string)
        (start: Invocation)
        (loopback: Invocation)
        (marker: string option)
        : CanaryCase list =
        let seals = sealViolationsOf start

        let started =
            seals
            |> List.exists (fun violation ->
                violation.Test = identity postSealStartClass postSealStartMethod
                && violation.Address = "192.0.2.1"
                && violation.Completed)

        let line = "EGRESS Ghcp.TestEgress.Canary.PostSealStartCanaryTests.ConnectAfterSealFailsTheProcess -> tcp 192.0.2.1:9"
        // A real socket's stop can carry an OS-dependent error tag, independent of the seal failure.
        let errors =
            [ "_OTHER"; "network_down"; "address_already_in_use"; "interrupted"; "in_progress"
              "already_in_progress"; "address_not_available"; "address_family_not_supported"; "connection_refused"
              "fault"; "invalid_argument"; "is_connected"; "network_unreachable"; "host_unreachable"
              "no_buffer_space_available"; "timed_out"; "access_denied"; "protocol_type" ]

        let afterSeal =
            line :: List.map (sprintf "%s (%s)" line) errors
            |> List.exists (fun expected -> printedToStderr expected " (after session seal)" start)

        let loopbackClean =
            loopback.ExitCode = 0
            && selfCheckPassed loopback
            && loopback.ReportCount = 1
            && printedExactly [] loopback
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
        let seals = sealViolationsOf invocation
        let expectedLine =
            "EGRESS Ghcp.TestEgress.Canary.PostSealInFlightCanaryTests.ConnectAfterSealThatNeverStopsFailsTheProcess -> tcp 192.0.2.1:9"

        let reported =
            seals
            |> List.exists (fun violation ->
                violation.Test = identity postSealInFlightClass postSealInFlightMethod
                && violation.Address = "192.0.2.1")
            && printedToStderr expectedLine " (after session seal, never completed)" invocation

        let neverCompleted =
            seals
            |> List.exists (fun violation ->
                violation.Test = identity postSealInFlightClass postSealInFlightMethod
                && not violation.Completed)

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
        let silent = printedExactly [] invocation

        let pending =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "pending"
                && violation.Test = identity sessionSealClass sessionSealMethod
                && violation.Address = "unknown, never completed")

        // The body passes (its manual call throws and is caught); the session-end entry is the failure.
        let totals = trxTotals invocation

        [ judge
              prefix
              "session-seal-refused"
              (invocation.ExitCode = 10
               && silent
               && pending.Length = 1
               && totals = Some(2, 1)
               && selfCheckPassed invocation
               && invocation.ReportCount = 1)
              (sprintf
                  "exit %d, no direct stderr lines in report %b, %d pending in report, summary %A, %d reports"
                  invocation.ExitCode
                  silent
                  pending.Length
                  totals
                  invocation.ReportCount) ]

    let private resultOverrideCases (prefix: string) (invocation: Invocation) : CanaryCase list =
        let atTarget =
            violationsOf invocation
            |> List.filter (fun violation ->
                violation.Kind = "connect"
                && violation.Test = identity resultOverrideClass resultOverrideMethod
                && violation.Transport = "tcp"
                && violation.Address = "192.0.2.1"
                && violation.Port = 9)

        let totals = trxTotals invocation

        // The override keeps the test result green; only the session-end entry fails the run.
        [ judge
              prefix
              "result-override-flagged"
              (invocation.ExitCode = 10
               && printedExactly [] invocation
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
        let resultsRoot = Path.Combine(root, "artifacts", "test-results", "test-egress", rid)

        if Directory.Exists resultsRoot then
            Directory.Delete(resultsRoot, recursive = true)

        let resultsDirectory (mode: string) (className: string) =
            Path.Combine(resultsRoot, mode, className)

        let jitDirectory = Path.Combine(runDirectory, "jit-build")
        let prepareJit () =
            let restore = DotNet.restore root

            if restore.ExitCode <> 0 then
                Error(failure "restore" restore)
            else
                // Run the build output directly: dotnet test can merge a crashed test process's stderr into stdout.
                let build =
                    Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes 20.0)) "dotnet"
                        [ "build"; CanaryProject; "-c"; "Release"; "--no-restore"; "-warnaserror"; "-o"; jitDirectory ]

                if build.ExitCode <> 0 then Error(failure "build" build) else Ok()

        match prepareJit () with
        | Error outcome -> outcome
        | Ok () ->
            let classes = if denied then canaryClasses @ [ reverseDnsClass ] else canaryClasses

            let jit =
                classes
                |> List.map (fun className ->
                    invokeJit runDirectory jitDirectory (resultsDirectory "jit" className) denied className)

            let aotDirectory = Path.Combine(root, "artifacts", "test-egress-canary", rid)

            if Directory.Exists aotDirectory then
                Directory.Delete(aotDirectory, recursive = true)

            Directory.CreateDirectory aotDirectory |> ignore

            let publish = DotNet.publishAotTests root CanaryProject rid aotDirectory

            if publish.ExitCode <> 0 then
                failure "publish" publish
            else
                let aot =
                    classes
                    |> List.map (fun className ->
                        invokeAot root runDirectory aotDirectory (resultsDirectory "aot" className) denied className)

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
