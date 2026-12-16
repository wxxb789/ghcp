namespace Ghcp.Harness

module DotNet =

    open System
    open System.IO

    let environment : (string * string option) list =
        [ "DOTNET_CLI_TELEMETRY_OPTOUT", Some "1"
          "DOTNET_NOLOGO", Some "1"
          "DOTNET_SKIP_FIRST_TIME_EXPERIENCE", Some "1" ]

    let private run (root: string) (timeout: TimeSpan) (arguments: string list) : Proc.ProcessResult =
        Proc.runCapture root environment (Some timeout) "dotnet" arguments

    let build (root: string) (configuration: string) : Proc.ProcessResult =
        run root (TimeSpan.FromMinutes 15.0) [ "build"; Repo.SolutionFileName; "-c"; configuration; "-warnaserror"; "-p:RestoreLockedMode=true" ]

    /// Restores the whole solution in locked mode without `-r`, so the RID set matches the committed lock files.
    let restore (root: string) : Proc.ProcessResult =
        run root (TimeSpan.FromMinutes 15.0) [ "restore"; Repo.SolutionFileName; "--locked-mode" ]

    let test (root: string) (project: string) (filter: string option) : Proc.ProcessResult =
        let arguments =
            [ "test"; project; "-c"; "Release"; "-p:RestoreLockedMode=true" ]
            @ (match filter with
               | Some value when not (String.IsNullOrWhiteSpace value) ->
                   [ "--"; "--treenode-filter"; value ]
               | _ -> [])

        Proc.runCapture
            root
            (environment @ [ ("GHCP_MOCK_CAPTURE_DIR", Some(Path.Combine(root, "artifacts", "mock-captures"))) ])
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
        let lines = Output.nonEmptyLines (Output.combined result.Stdout result.Stderr)

        let value (prefix: string) =
            lines
            |> Array.tryPick (fun line ->
                let trimmed = line.Trim()

                if trimmed.StartsWith(prefix, StringComparison.Ordinal) then
                    Some(trimmed.Substring(prefix.Length).Trim())
                else
                    None)

        match value "total:", value "failed:" with
        | Some total, Some failed -> sprintf "%s tests, %s failed" total failed
        | _ -> sprintf "exit %d" result.ExitCode

    /// The `total:`/`failed:` pair of the Microsoft.Testing.Platform summary, when the run printed one.
    let testTotals (result: Proc.ProcessResult) : (int * int) option =
        let lines = Output.nonEmptyLines (Output.combined result.Stdout result.Stderr)

        let value (prefix: string) =
            lines
            |> Array.tryPick (fun line ->
                let trimmed = line.Trim()

                if trimmed.StartsWith(prefix, StringComparison.Ordinal) then
                    match Int32.TryParse(trimmed.Substring(prefix.Length).Trim()) with
                    | true, parsed -> Some parsed
                    | _ -> None
                else
                    None)

        match value "total:", value "failed:" with
        | Some total, Some failed -> Some(total, failed)
        | _ -> None
