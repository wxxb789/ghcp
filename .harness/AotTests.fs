namespace Ghcp.Harness

module AotTests =

    open System
    open System.IO

    [<Literal>]
    let CodecProject = "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj"

    type AotTestOutcome =
        { Passed: bool
          Detail: string
          Lines: string list }

    let private fail (detail: string) (lines: string list) : AotTestOutcome =
        { Passed = false
          Detail = detail
          Lines = lines }

    let private egressDirectory (root: string) (name: string) : string =
        Path.Combine(root, "artifacts", "test-egress", "test-aot", name)

    /// Publishes the codec suite as a NativeAOT executable for the host RID, runs it, and requires the
    /// same number of tests as the JIT run with zero failures and a clean egress report from both.
    let run (root: string) (rid: string) (captureRun: string) : AotTestOutcome =
        let output = Path.Combine(root, "artifacts", "aot-tests", rid)
        Directory.CreateDirectory output |> ignore

        let restore = DotNet.restore root

        if restore.ExitCode <> 0 then
            fail (sprintf "restore exited %d" restore.ExitCode) (Output.failLines (Output.combined restore.Stdout restore.Stderr))
        else
            let jitEgress = egressDirectory root "jit"
            let jitCapture = MockCaptures.suiteDirectory captureRun CodecProject
            let jit = DotNet.test root CodecProject None jitEgress jitCapture
            let publish = DotNet.publishAotTests root CodecProject rid output

            if publish.ExitCode <> 0 then
                fail
                    (sprintf "dotnet publish %s exited %d" CodecProject publish.ExitCode)
                    (Output.failLines (Output.combined publish.Stdout publish.Stderr))
            else
                let executable = Path.Combine(output, "Ghcp.CodecTests" + Host.executableSuffix())

                if not (File.Exists executable) then
                    fail (sprintf "published AOT test executable missing: %s" executable) []
                else
                    // The published test binary carries Microsoft.Testing.Extensions.Telemetry, so it takes the
                    // same opt-out as the `dotnet test` children.
                    let aotEgress = egressDirectory root "aot"

                    if Directory.Exists aotEgress then
                        Directory.Delete(aotEgress, recursive = true)

                    Directory.CreateDirectory aotEgress |> ignore

                    let reportDirectory = EvidenceClauses.prepareReportDirectory root aotEgress

                    let aot =
                        Proc.runCapture
                            output
                            (DotNet.environment @ [ ("GHCP_TEST_EGRESS_DIR", Some aotEgress) ])
                            (Some(TimeSpan.FromMinutes 20.0))
                            executable
                            ([ "--results-directory"; reportDirectory ] @ EvidenceClauses.trxSwitches)
                        |> EvidenceClauses.recordReportOrigin root reportDirectory

                    let egress =
                        [ "jit", jitEgress; "aot", aotEgress ]
                        |> List.map (fun (label, directory) ->
                            label, TestEgress.checkSuiteReport directory)

                    let egressLines =
                        egress
                        |> List.choose (fun (label, result) ->
                            match result with
                            | Ok detail -> Some(sprintf "%s %s" label detail)
                            | Error message -> Some(sprintf "%s egress: %s" label message))

                    let egressClean =
                        egress |> List.forall (fun (_, result) -> match result with Ok _ -> true | Error _ -> false)

                    let jitCounters = EvidenceClauses.readCounters root jitEgress
                    let aotCounters = EvidenceClauses.readCounters root aotEgress

                    let failedNames report (counters: Result<TrxCounters.Counters, string>) exitCode =
                        let failed =
                            match counters with
                            | Ok values -> values.Failed
                            | Error _ -> if exitCode <> 0 then 1 else 0

                        if exitCode <> 0 || failed > 0 then
                            match TrxCounters.failedTestNames report with
                            | Ok names -> names
                            | Error message -> [ "unreadable TRX failed test names: " + message ]
                        else
                            []

                    let jitFailedNames = failedNames (EvidenceClauses.reportFile root jitEgress) jitCounters jit.ExitCode
                    let aotFailedNames = failedNames (EvidenceClauses.reportFile root aotEgress) aotCounters aot.ExitCode

                    match jitCounters, aotCounters with
                    | Ok jitCounts, Ok aotCounts ->
                        let passed =
                            jitCounts.Total > 0
                            && jitCounts.Passed > 0
                            && jitCounts.Failed = 0
                            && aotCounts.Total = jitCounts.Total
                            && aotCounts.Passed = jitCounts.Passed
                            && aotCounts.Failed = 0
                            && jit.ExitCode = 0
                            && aot.ExitCode = 0
                            && egressClean

                        let detail =
                            sprintf
                                "JIT %d tests/%d passed/%d failed; AOT %d tests/%d passed/%d failed (%s); %s"
                                jitCounts.Total
                                jitCounts.Passed
                                jitCounts.Failed
                                aotCounts.Total
                                aotCounts.Passed
                                aotCounts.Failed
                                (Publish.megabytes (FileInfo(executable).Length) |> sprintf "%.2f MB")
                                (String.concat "; " egressLines)

                        let failedNames =
                            [ if not jitFailedNames.IsEmpty then
                                  yield "JIT failed tests: " + String.concat ", " jitFailedNames
                              if not aotFailedNames.IsEmpty then
                                  yield "AOT failed tests: " + String.concat ", " aotFailedNames ]
                            |> String.concat "; "

                        { Passed = passed
                          Detail = if failedNames = "" then detail else detail + "; " + failedNames
                          Lines =
                            if passed then
                                []
                            else
                                [ for testName in jitFailedNames do
                                      yield "JIT failed test: " + testName
                                  for testName in aotFailedNames do
                                      yield "AOT failed test: " + testName
                                  yield! Output.failLines (Output.combined jit.Stdout jit.Stderr)
                                  yield! Output.failLines (Output.combined aot.Stdout aot.Stderr)
                                  for _, result in egress do
                                      match result with
                                      | Ok _ -> ()
                                      | Error message -> yield message ] }
                    | Error message, _
                    | _, Error message ->
                        let failedNames =
                            [ if not jitFailedNames.IsEmpty then
                                  yield "JIT failed tests: " + String.concat ", " jitFailedNames
                              if not aotFailedNames.IsEmpty then
                                  yield "AOT failed tests: " + String.concat ", " aotFailedNames ]
                            |> String.concat "; "

                        fail
                            ("could not read JIT/AOT TRX counters: " + message
                             + (if failedNames = "" then "" else "; " + failedNames))
                            ([ for testName in jitFailedNames -> "JIT failed test: " + testName ]
                             @ [ for testName in aotFailedNames -> "AOT failed test: " + testName ]
                             @ Output.failLines (Output.combined jit.Stdout jit.Stderr)
                             @ Output.failLines (Output.combined aot.Stdout aot.Stderr))
