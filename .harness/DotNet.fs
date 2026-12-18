namespace Ghcp.Harness

/// Mock capture layout shared by `test`, `smoke`, the gate scanner and the deprecated-field guard.
module MockCaptures =

    open System.IO

    let directory (root: string) : string = Path.Combine(root, "artifacts", "mock-captures")

    let testDirectory (root: string) : string = Path.Combine(directory root, "test")

    let suiteDirectory (root: string) (project: string) : string =
        Path.Combine(testDirectory root, Path.GetFileNameWithoutExtension project)

    let smokeDirectory (root: string) : string = Path.Combine(directory root, "smoke")

    let fileCount (directory: string) : int =
        if Directory.Exists directory then
            Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.AllDirectories) |> Seq.length
        else
            0

    let coverage (root: string) : (string * int) list =
        [ "test", fileCount (testDirectory root)
          "smoke", fileCount (smokeDirectory root) ]

    let missingSources (root: string) : string list =
        coverage root
        |> List.choose (fun (name, count) -> if count < 1 then Some name else None)

    let coverageDetail (root: string) : string =
        coverage root
        |> List.map (fun (name, count) -> sprintf "%s %d capture files >= 1" name count)
        |> String.concat ", "

module DotNet =

    open System
    open System.IO
    open System.Text.RegularExpressions

    let environment : (string * string option) list =
        [ "DOTNET_CLI_TELEMETRY_OPTOUT", Some "1"
          "TESTINGPLATFORM_TELEMETRY_OPTOUT", Some "1"
          "DOTNET_NOLOGO", Some "1"
          "DOTNET_SKIP_FIRST_TIME_EXPERIENCE", Some "1" ]

    let private ansiEscape = Regex("\u001b\\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled)

    /// GitHub runners colour the Microsoft.Testing.Platform summary, so `ESC[m  total: 14` never matched a
    /// `total:` prefix before. Stripping CSI sequences keeps the parse working on a coloured and a plain runner.
    let stripAnsi (text: string) : string = ansiEscape.Replace(text, "")

    /// The `total:`/`failed:` pair of the Microsoft.Testing.Platform summary, when the run printed one.
    let summaryTotals (lines: string[]) : (int * int) option =
        let value (prefix: string) =
            lines
            |> Array.tryPick (fun line ->
                let trimmed = (stripAnsi line).Trim()

                if trimmed.StartsWith(prefix, StringComparison.Ordinal) then
                    match Int32.TryParse(trimmed.Substring(prefix.Length).Trim()) with
                    | true, parsed -> Some parsed
                    | _ -> None
                else
                    None)

        match value "total:", value "failed:" with
        | Some total, Some failed -> Some(total, failed)
        | _ -> None

    let private run (root: string) (timeout: TimeSpan) (arguments: string list) : Proc.ProcessResult =
        Proc.runCapture root environment (Some timeout) "dotnet" arguments

    let build (root: string) (configuration: string) : Proc.ProcessResult =
        run root (TimeSpan.FromMinutes 15.0) [ "build"; Repo.SolutionFileName; "-c"; configuration; "-warnaserror"; "-p:RestoreLockedMode=true" ]

    /// Restores the whole solution in locked mode without `-r`, so the RID set matches the committed lock files.
    let restore (root: string) : Proc.ProcessResult =
        run root (TimeSpan.FromMinutes 15.0) [ "restore"; Repo.SolutionFileName; "--locked-mode" ]

    /// Runs one test project with its own egress report directory, cleared first so a stale report cannot pass.
    let test (root: string) (project: string) (filter: string option) (egressDirectory: string) : Proc.ProcessResult =
        if Directory.Exists egressDirectory then
            Directory.Delete(egressDirectory, recursive = true)

        Directory.CreateDirectory egressDirectory |> ignore

        let captureDirectory = MockCaptures.suiteDirectory root project

        if Directory.Exists captureDirectory then
            Directory.Delete(captureDirectory, recursive = true)

        Directory.CreateDirectory captureDirectory |> ignore

        let arguments =
            [ "test"; project; "-c"; "Release"; "-p:RestoreLockedMode=true" ]
            @ (match filter with
               | Some value when not (String.IsNullOrWhiteSpace value) ->
                   [ "--"; "--treenode-filter"; value ]
               | _ -> [])

        Proc.runCapture
            root
            (environment
             @ [ ("GHCP_MOCK_CAPTURE_DIR", Some captureDirectory)
                 ("GHCP_TEST_EGRESS_DIR", Some egressDirectory) ])
            (Some(TimeSpan.FromMinutes 20.0))
            "dotnet"
            arguments

    let publish (root: string) (project: string) (rid: string) (outputDirectory: string) : Proc.ProcessResult =
        run
            root
            (TimeSpan.FromMinutes 40.0)
            [ "publish"
              project
              "-c"
              "Release"
              "-r"
              rid
              "--self-contained"
              "-warnaserror"
              "--no-restore"
              "-o"
              outputDirectory ]

    let format (root: string) : Proc.ProcessResult =
        run root (TimeSpan.FromMinutes 20.0) [ "format"; Repo.SolutionFileName; "--verify-no-changes" ]

    /// Builds the net10.0 harness project that proves `.harness/*.fs` compiles for fsion's daemon.
    let buildHarness (root: string) (project: string) : Proc.ProcessResult =
        run root (TimeSpan.FromMinutes 10.0) [ "build"; project; "-c"; "Release"; "-warnaserror"; "-p:RestoreLockedMode=true" ]

    /// Publishes a TUnit test project as a NativeAOT executable without touching the RID graph.
    let publishAotTests (root: string) (project: string) (rid: string) (outputDirectory: string) : Proc.ProcessResult =
        run
            root
            (TimeSpan.FromMinutes 40.0)
            [ "publish"
              project
              "-c"
              "Release"
              "-r"
              rid
              "--self-contained"
              "-warnaserror"
              "--no-restore"
              "-p:PublishAot=true"
              "-o"
              outputDirectory ]

    let testCounts (result: Proc.ProcessResult) : string =
        match summaryTotals (Output.nonEmptyLines (Output.combined result.Stdout result.Stderr)) with
        | Some(total, failed) -> sprintf "%d tests, %d failed" total failed
        | _ -> sprintf "exit %d" result.ExitCode

    let private failedTestPattern =
        Regex(@"^\s*failed\s+(.+?)\s+\(\d[^)]*\)\s*$", RegexOptions.Compiled)

    /// Test names TUnit reports as `failed <name> (<duration>)`, with ANSI colour stripped and duplicates
    /// dropped in first-seen order. Summary lines such as `failed: 2` and `failed with ...` are not names.
    let failedTestNamesFromText (text: string) : string list =
        let seen = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
        let names = ResizeArray<string>()

        for line in Output.nonEmptyLines text do
            let text = (stripAnsi line).Trim()
            let matched = failedTestPattern.Match text

            let name =
                if matched.Success then
                    Some(matched.Groups.[1].Value.Trim())
                elif text.StartsWith("failed ", StringComparison.Ordinal) then
                    let rest = text.Substring("failed ".Length).Trim()
                    if rest.Length > 0 && not (rest.StartsWith("with ", StringComparison.Ordinal)) then Some rest else None
                else
                    None

            match name with
            | Some value when value.Length > 0 && seen.Add value -> names.Add value
            | _ -> ()

        List.ofSeq names

    let failedTestNames (result: Proc.ProcessResult) : string list =
        failedTestNamesFromText (Output.combined result.Stdout result.Stderr)

    /// The `total:`/`failed:` pair of the Microsoft.Testing.Platform summary, when the run printed one.
    let testTotals (result: Proc.ProcessResult) : (int * int) option =
        summaryTotals (Output.nonEmptyLines (Output.combined result.Stdout result.Stderr))
