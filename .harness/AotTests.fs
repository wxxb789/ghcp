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
    /// same number of passing tests as the JIT run and a clean egress report from both.
    let run (root: string) (rid: string) (captureRun: string) : AotTestOutcome =
        let output = Path.Combine(root, "artifacts", "aot-tests", rid)
        Directory.CreateDirectory output |> ignore

        let restore = DotNet.restore root

        if restore.ExitCode <> 0 then
            fail (sprintf "restore exited %d" restore.ExitCode) (Output.failLines (Output.combined restore.Stdout restore.Stderr))
        else
            let jitEgress = egressDirectory root "jit"
            let jitCapture = MockCaptures.suiteDirectory captureRun CodecProject
            let jit = (DotNet.test root CodecProject None jitEgress jitCapture).Result
            let publish = DotNet.publishAotTests root CodecProject rid output

            if publish.ExitCode <> 0 then
                fail
                    (sprintf "dotnet publish %s exited %d" CodecProject publish.ExitCode)
                    (Output.failLines (Output.combined publish.Stdout publish.Stderr))
            else
                let executable =
                    Proc.publishedExecutable root (Path.Combine(output, "Ghcp.CodecTests" + Host.executableSuffix()))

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
                            (Proc.publishedExecutable root executable)
                            ([ "--results-directory"; reportDirectory ] @ EvidenceClauses.trxSwitches reportDirectory)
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

                    let jitReport = EvidenceClauses.reportFile root jitEgress
                    let aotReport = EvidenceClauses.reportFile root aotEgress
                    let jitCounters = TrxCounters.readCompleted rid jitReport
                    let aotCounters = TrxCounters.readCompleted rid aotReport

                    // Failed names come from the TRX; the first failures also carry their `ErrorInfo/Message`, so the
                    // CI log keeps the assertion text even when no TRX artifact is uploaded.
                    let failedTests report (counters: Result<TrxCounters.Completion, string>) exitCode =
                        match counters with
                        | Ok _ when exitCode = 0 -> [], []
                        | _ ->
                            match TrxCounters.failedTestNames report with
                            | Ok failed ->
                                failed |> List.map fst,
                                failed |> List.truncate 3 |> List.map (fun (name, message) -> name + ": " + message)
                            | Error message -> [ "unreadable TRX failed test names: " + message ], []

                    let jitFailedNames, jitMessages = failedTests jitReport jitCounters jit.ExitCode
                    let aotFailedNames, aotMessages = failedTests aotReport aotCounters aot.ExitCode

                    let failedNamesDetail =
                        [ if not jitFailedNames.IsEmpty then
                              yield "; JIT failed tests: " + String.concat ", " jitFailedNames
                          if not aotFailedNames.IsEmpty then
                              yield "; AOT failed tests: " + String.concat ", " aotFailedNames ]
                        |> String.concat ""

                    let failureLines () =
                        [ for message in jitMessages do
                              yield "JIT failure: " + message
                          for message in aotMessages do
                              yield "AOT failure: " + message
                          for testName in jitFailedNames do
                              yield "JIT failed test: " + testName
                          for testName in aotFailedNames do
                              yield "AOT failed test: " + testName
                          yield! Output.failLines (Output.combined jit.Stdout jit.Stderr)
                          yield! Output.failLines (Output.combined aot.Stdout aot.Stderr) ]

                    match jitCounters, aotCounters with
                    | Ok jitCounts, Ok aotCounts ->
                        let skippedCount (skipped: Map<string, int>) =
                            skipped |> Map.values |> Seq.sum
                        let formatSkipped (skipped: Map<string, int>) =
                            skipped
                            |> Map.toSeq
                            |> Seq.map (fun (name, count) -> if count = 1 then name else sprintf "%s (x%d)" name count)
                            |> String.concat ", "

                        let passed =
                            // Equal records mean the same passing count and the same skipped tests.
                            aotCounts = jitCounts
                            && jit.ExitCode = 0
                            && aot.ExitCode = 0
                            && egressClean

                        let detail =
                            sprintf
                                "JIT %d tests/%d passed/%d failed/%d skipped; AOT %d tests/%d passed/%d failed/%d skipped (%s); %s"
                                jitCounts.Counters.Total
                                jitCounts.Counters.Passed
                                jitCounts.Counters.Failed
                                (skippedCount jitCounts.Skipped)
                                aotCounts.Counters.Total
                                aotCounts.Counters.Passed
                                aotCounts.Counters.Failed
                                (skippedCount aotCounts.Skipped)
                                (Publish.megabytes (FileInfo(executable).Length) |> sprintf "%.2f MB")
                                (String.concat "; " egressLines)

                        { Passed = passed
                          Detail = detail + failedNamesDetail
                          Lines =
                            if passed then
                                []
                            else
                                [ if aotCounts.Skipped <> jitCounts.Skipped then
                                      yield "JIT skipped tests: " + formatSkipped jitCounts.Skipped
                                      yield "AOT skipped tests: " + formatSkipped aotCounts.Skipped
                                  yield! failureLines ()
                                  for _, result in egress do
                                      match result with
                                      | Ok _ -> ()
                                      | Error message -> yield message ] }
                    | _ ->
                        let messages =
                            [ for counters in [ jitCounters; aotCounters ] do
                                  match counters with
                                  | Ok _ -> ()
                                  | Error message -> yield message ]
                            |> String.concat "; "

                        fail ("could not read JIT/AOT TRX counters: " + messages + failedNamesDetail) (failureLines ())
