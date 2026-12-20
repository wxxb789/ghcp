namespace Ghcp.Harness

module SelfTestCli =

    open System
    open System.IO
    open System.Text.Json

    let caseName = "cli.zero-match-filter"

    let private withTree (action: string -> 'a) : 'a =
        let directory = Directory.CreateTempSubdirectory("ghcp-self-test-cli-").FullName

        try
            action directory
        finally
            Directory.Delete(directory, recursive = true)

    let private zeroMatch (root: string) : bool * string =
        withTree (fun temp ->
            let run args =
                Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes 10.0)) "dotnet" ("fsi" :: "build.fsx" :: args)

            let unmatched expected (result: ProcCapture) =
                result.ExitCode = 1 && result.Stdout = expected + Environment.NewLine

            let casesPath = Path.Combine(temp, "cases.json")
            let self = run [ "self-test"; "--filter"; "no-such-case"; "--json"; casesPath ]
            let selfPassed =
                unmatched "0 cases matched filter 'no-such-case'" self
                && File.Exists casesPath
                && (use stream = File.OpenRead casesPath
                    use document = JsonDocument.Parse stream
                    document.RootElement.GetProperty("cases").GetArrayLength() = 0)

            let jit = run [ "test"; "--filter"; "/*/*/NoSuchClassZz/*" ]
            let jitPassed = unmatched "0 cases matched filter '/*/*/NoSuchClassZz/*'" jit

            // A report from a previous invocation cannot count as a match. Only this case's file is removed.
            let legacyResults = Directory.CreateDirectory(Path.Combine(root, "BenchmarkDotNet.Artifacts", "results"))
            let staleReport = Path.Combine(legacyResults.FullName, Guid.NewGuid().ToString("N") + "-report-full-compressed.json")
            let bench, stalePreserved =
                File.WriteAllText(staleReport, "{\"Benchmarks\":[{\"Method\":\"ParseWholePayload\"}]}")

                try
                    let result = run [ "bench"; "micro"; "--filter"; "NoSuchBenchZz"; "--job"; "dry" ]
                    result, File.Exists staleReport
                finally
                    File.Delete staleReport

            let benchPassed = unmatched "0 cases matched filter 'NoSuchBenchZz'" bench && stalePreserved
            let aot = run [ "test"; "--aot"; "--filter"; "X" ]
            let aotPassed = aot.ExitCode = 2 && aot.Stderr = "error: test --aot does not support --filter" + Environment.NewLine

            let detail =
                [ "self-test", self, selfPassed; "test", jit, jitPassed; "bench micro", bench, benchPassed; "test --aot", aot, aotPassed ]
                |> List.map (fun (name, result, passed) -> sprintf "%s: exit=%d, diagnostic and evidence=%b" name result.ExitCode passed)
                |> String.concat "; "

            selfPassed && jitPassed && benchPassed && aotPassed, detail)

    let private blankFilters (root: string) : bool * string =
        withTree (fun temp ->
            // Load the real CLI in an isolated tree. If validation regresses, no SDK project or suite can run here.
            File.Copy(Path.Combine(root, "global.json"), Path.Combine(temp, "global.json"))
            File.Copy(Path.Combine(root, Repo.SolutionFileName), Path.Combine(temp, Repo.SolutionFileName))
            let harness = Directory.CreateDirectory(Path.Combine(temp, ".harness")).FullName

            for source in Directory.EnumerateFiles(Path.Combine(root, ".harness"), "*.fs") do
                File.Copy(source, Path.Combine(harness, Path.GetFileName source))
            File.Copy(Path.Combine(root, ".harness", "All.fsx"), Path.Combine(harness, "All.fsx"))

            let driver = Path.Combine(temp, "BlankFilters.fsx")
            File.WriteAllText(driver, """#load ".harness/All.fsx"

open System
open System.IO
open Ghcp.Harness

let blank = " \t "
let invocations =
    [ [| "self-test"; "--filter"; blank; "--json"; "cases.json" |]
      [| "test"; "--filter"; blank |]
      [| "bench"; "micro"; "--filter"; blank; "--job"; "dry" |] ]

let errors =
    use usage = new StringWriter()
    Cli.usage usage
    let expected = "error: --filter must be nonblank" + Environment.NewLine + usage.ToString()
    let stdout, stderr = Console.Out, Console.Error

    [ for args in invocations do
          use output = new StringWriter()
          use error = new StringWriter()
          let code =
              try
                  Console.SetOut output
                  Console.SetError error
                  try Cli.main args
                  with ex ->
                      error.WriteLine ex.Message
                      1
              finally
                  Console.SetOut stdout
                  Console.SetError stderr

          if code <> 2 || output.ToString() <> "" || error.ToString() <> expected then
              yield sprintf "%s: exit=%d, diagnostic matched=%b" args.[0] code (error.ToString() = expected) ]

for error in errors do Console.Error.WriteLine error
let wroteArtifacts = Directory.Exists "artifacts" || File.Exists "cases.json"
if wroteArtifacts then Console.Error.WriteLine "a whitespace-only filter started command work"
exit (if errors.IsEmpty && not wroteArtifacts then 0 else 1)
            """)

            let result = Proc.runCapture temp DotNet.environment (Some(TimeSpan.FromMinutes 2.0)) "dotnet" [ "fsi"; "--quiet"; driver ]
            result.ExitCode = 0,
            (if result.ExitCode = 0 then "self-test, test, and bench micro rejected whitespace without artifacts"
             else sprintf "isolated CLI driver exited %d: %s" result.ExitCode result.Stderr))

    let private suiteExitEight (root: string) : bool * string =
        withTree (fun temp ->
            let filter = Some "/*/*/NoSuchClassZz/*"
            let result = DotNet.test root "tests/Ghcp.CodecTests/Ghcp.CodecTests.csproj" filter (Path.Combine(temp, "egress"))
            let filtered = FilterOutcome.suite filter result
            let unfiltered = FilterOutcome.suite None result
            result.ExitCode = 8 && filtered = FilterOutcome.SuiteUnmatched && unfiltered = FilterOutcome.SuiteFailed,
            sprintf "MTP exit=%d; filtered=%A; unfiltered=%A" result.ExitCode filtered unfiltered)

    let private parity (root: string) (oldJson: string) (newJson: string) (reconcileJson: string option) (verify: int -> JsonElement -> bool) : bool * string =
        withTree (fun temp ->
            let write name (text: string) =
                let path = Path.Combine(temp, name)
                File.WriteAllText(path, text)
                path

            write "Source.cs" "// old rule matched only this comment\nclass Source { } // mixed code and comment\n"
            |> ignore

            let oldPath = write "old.json" oldJson
            let newPath = write "new.json" newJson
            let reconciliations = reconcileJson |> Option.map (write "reconcile.json")
            let report = Path.Combine(temp, "parity.json")
            use diagnostic = new StringWriter()
            let code = ScanParity.run TextWriter.Null diagnostic root oldPath newPath reconciliations (Some temp) (Some report)

            if File.Exists report then
                use stream = File.OpenRead report
                use document = JsonDocument.Parse stream
                verify code document.RootElement, sprintf "exit=%d; %s" code (document.RootElement.GetRawText())
            else
                false, sprintf "exit=%d; %O" code diagnostic)

    let private reconciledCase (root: string) : bool * string =
        parity root
            """{"findings":[{"rule":"C","path":"Source.cs","line":1},{"rule":"M","path":"Source.cs","line":3},{"rule":"E","path":"Source.cs","line":4}]}"""
            """{"findings":[{"rule":"E","path":"Source.cs","line":4},{"rule":"M","path":"Source.cs","line":6}]}"""
            (Some """{"schema":1,"reconciliations":[{"rule":"M","path":"Source.cs","line":3,"newLine":6},{"rule":"C","path":"Source.cs","line":1,"reason":"inside a comment"}]}""")
            (fun exit result ->
                let accepted = result.GetProperty "reconciliations"
                exit = 0 && accepted.GetArrayLength() = 2
                && accepted.[0].GetProperty("newLine").GetInt32() = 6
                && accepted.[1].GetProperty("reason").GetString() = "inside a comment"
                && result.GetProperty("missing").GetArrayLength() = 0)

    let private missingCase (root: string) : bool * string =
        parity root
            """{"findings":[{"rule":"M","path":"Source.cs","line":3},{"rule":"M","path":"Source.cs","line":3}]}"""
            """{"findings":[{"rule":"M","path":"Source.cs","line":3}]}"""
            None
            (fun exit result ->
                let remaining = result.GetProperty "missing"
                exit = 1 && remaining.GetArrayLength() = 1 && remaining.[0].GetProperty("line").GetInt32() = 3)

    let private invalidCase (root: string) : bool * string =
        parity root
            """{"findings":[{"rule":"C","path":"Source.cs","line":2},{"rule":"M","path":"Source.cs","line":3},{"rule":"M","path":"Source.cs","line":4}]}"""
            """{"findings":[{"rule":"M","path":"Source.cs","line":6}]}"""
            (Some """{"schema":1,"reconciliations":[{"rule":"C","path":"Source.cs","line":2,"reason":"inside a comment"},{"rule":"M","path":"Source.cs","line":3,"newLine":6},{"rule":"M","path":"Source.cs","line":4,"newLine":6}]}""")
            (fun exit result ->
                let remaining = result.GetProperty "missing"
                exit = 1 && result.GetProperty("reconciliations").GetArrayLength() = 1
                && [ for item in remaining.EnumerateArray() -> item.GetProperty("line").GetInt32() ] = [ 2; 4 ]
                && result.GetProperty("errors").GetArrayLength() = 2)

    let private implementations =
        [ caseName, zeroMatch
          "cli.blank-filter", blankFilters
          "cli.unfiltered-suite-exit-eight", suiteExitEight
          "scan-parity.reconciled", reconciledCase
          "scan-parity.missing", missingCase
          "scan-parity.invalid-reconciliation", invalidCase ]

    let caseNames = implementations |> List.map fst

    let cases (root: string) (filter: string option) : (string * bool * string) list =
        [ for name, run in implementations do
              if filter.IsNone || filter = Some name then
                  let passed, detail = run root
                  yield name, passed, detail ]
