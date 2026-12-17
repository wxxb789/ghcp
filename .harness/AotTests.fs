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

    /// Publishes the codec suite as a NativeAOT executable for the host RID, runs it, and requires the
    /// same number of tests as the JIT run with zero failures.
    let run (root: string) (rid: string) : AotTestOutcome =
        let output = Path.Combine(root, "artifacts", "aot-tests", rid)
        Directory.CreateDirectory output |> ignore

        let restore = DotNet.restore root

        if restore.ExitCode <> 0 then
            fail (sprintf "restore exited %d" restore.ExitCode) (Output.failLines (Output.combined restore.Stdout restore.Stderr))
        else
            let jit = DotNet.test root CodecProject None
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
                    let aot = Proc.runCapture output DotNet.environment (Some(TimeSpan.FromMinutes 20.0)) executable []

                    match DotNet.testTotals jit, DotNet.testTotals aot with
                    | Some(jitTotal, jitFailed), Some(aotTotal, aotFailed) ->
                        let passed = jitFailed = 0 && aotFailed = 0 && aotTotal = jitTotal && aot.ExitCode = 0

                        let detail =
                            sprintf
                                "JIT %d tests/%d failed; AOT %d tests/%d failed (%s)"
                                jitTotal
                                jitFailed
                                aotTotal
                                aotFailed
                                (Publish.megabytes (FileInfo(executable).Length) |> sprintf "%.2f MB")

                        { Passed = passed
                          Detail = detail
                          Lines =
                            if passed then
                                []
                            else
                                Output.failLines (Output.combined aot.Stdout aot.Stderr) }
                    | _ ->
                        fail
                            "the JIT or AOT run printed no `total:`/`failed:` summary"
                            (Output.failLines (Output.combined aot.Stdout aot.Stderr))
