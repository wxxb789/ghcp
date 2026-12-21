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

                    let aot =
                        Proc.runCapture
                            output
                            (DotNet.environment @ [ ("GHCP_TEST_EGRESS_DIR", Some aotEgress) ])
                            (Some(TimeSpan.FromMinutes 20.0))
                            executable
                            []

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

                    let jitFailedNames =
                        if jit.ExitCode <> 0 then DotNet.failedTestNames jit else []

                    let aotFailedNames =
                        if aot.ExitCode <> 0 then DotNet.failedTestNames aot else []

                    match DotNet.testTotals jit, DotNet.testTotals aot with
                    | Some(jitTotal, jitFailed), Some(aotTotal, aotFailed) ->
                        let passed =
                            jitFailed = 0
                            && aotFailed = 0
                            && aotTotal = jitTotal
                            && aot.ExitCode = 0
                            && egressClean

                        let detail =
                            sprintf
                                "JIT %d tests/%d failed; AOT %d tests/%d failed (%s); %s"
                                jitTotal
                                jitFailed
                                aotTotal
                                aotFailed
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
                    | _ ->
                        fail
                            "the JIT or AOT run printed no `total:`/`failed:` summary"
                            (Output.failLines (Output.combined aot.Stdout aot.Stderr))
