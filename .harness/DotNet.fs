namespace Ghcp.Harness

module DotNet =

    open System
    open System.Collections.Generic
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

    let mutable private restoreConfigFile = None
    let private restorePreflight = Dictionary<string, RestorePolicy.Finding list>()

    let setRestoreConfigFile (path: string option) =
        restoreConfigFile <- Option.map Path.GetFullPath path
        restorePreflight.Clear()

    let activeRestoreConfigFile () = restoreConfigFile

    let private graphFindings root target inputs configuration rid config =
        match RestorePolicy.checkGraph root environment target inputs configuration rid config with
        | Ok () -> []
        | Error findings -> findings

    let private checkAllRestoreInputs root =
        match RestorePolicy.checkRepository root restoreConfigFile with
        | Error findings -> findings
        | Ok config ->
            match Repo.enumerateSourceFiles root [] [ ".csproj"; ".fsproj" ] with
            | [] -> []
            | target :: _ as projects ->
                MsBuild.securityMatrix
                |> List.tryPick (fun (configuration, rid) ->
                    match graphFindings root target projects (Some configuration) (Some rid) config with
                    | [] -> None
                    | findings ->
                        let label = if rid = "" then configuration + "/neutral" else configuration + "/" + rid
                        Some(findings |> List.map (fun finding -> { finding with Message = label + ": " + finding.Message })))
                |> Option.defaultValue []

    /// Check the whole restore set before starting a gate or loading an analyzer. Cache the
    /// complete decision for the invocation (including a refusal), shared by all guard callers.
    let restorePolicyFindings (root: string) : RestorePolicy.Finding list =
        let root = Path.GetFullPath root
        match restorePreflight.TryGetValue root with
        | true, findings -> findings
        | _ ->
            let findings = checkAllRestoreInputs root
            restorePreflight.[root] <- findings
            findings

    let private rejected findings =
        ProcCapture.create 1 "" (String.Join(Environment.NewLine, List.map RestorePolicy.format findings)) false false

    let private checkedRestore (root: string) target configuration timeout : Proc.ProcessResult =
        let root = Path.GetFullPath root
        let fullPath = Path.GetFullPath(target, root)
        if not (File.Exists fullPath) then
            rejected [ { Rule = "SCAN.restore"; Path = target; Line = 0; Message = "restore input does not exist" } ]
        else
            match RestorePolicy.checkRepository root restoreConfigFile with
            | Error findings -> rejected findings
            | Ok config ->
                match graphFindings root target [] configuration None config with
                | [] ->
                    run root timeout
                        ([ "restore"; fullPath; "--locked-mode"; "--configfile"; RestorePolicy.configPath config ]
                         @ RestorePolicy.properties configuration)
                | findings -> rejected findings

    let restoreProject (root: string) (project: string) : Proc.ProcessResult =
        checkedRestore root project None (TimeSpan.FromMinutes 10.0)

    /// Make implicit restore explicit so a refused feed never reaches a build, test or run.
    let runWithRestore root env timeout target configuration arguments : Proc.ProcessResult =
        match arguments with
        | verb :: rest ->
            let restored = checkedRestore root target (Some configuration) timeout
            if restored.ExitCode <> 0 then restored
            else Proc.runCapture root env (Some timeout) "dotnet" (verb :: "--no-restore" :: rest)
        | [] -> invalidArg (nameof arguments) "expected a dotnet command"

    let build (root: string) (configuration: string) : Proc.ProcessResult =
        runWithRestore root environment (TimeSpan.FromMinutes 15.0) Repo.SolutionFileName configuration
            [ "build"; Repo.SolutionFileName; "-c"; configuration; "-warnaserror" ]

    /// Restores the whole solution in locked mode without `-r`, so the RID set matches the committed lock files.
    let restore (root: string) : Proc.ProcessResult =
        checkedRestore root Repo.SolutionFileName None (TimeSpan.FromMinutes 15.0)

    /// Runs one test project with its own egress report directory, cleared first so a stale report cannot pass.
    let test (root: string) (project: string) (filter: string option) (egressDirectory: string) : Proc.ProcessResult =
        if Directory.Exists egressDirectory then
            Directory.Delete(egressDirectory, recursive = true)

        Directory.CreateDirectory egressDirectory |> ignore

        let arguments =
            [ "test"; project; "-c"; "Release" ]
            @ (match filter with
               | Some value when not (String.IsNullOrWhiteSpace value) ->
                   [ "--"; "--treenode-filter"; value ]
               | _ -> [])

        runWithRestore
            root
            (environment
             @ [ ("GHCP_MOCK_CAPTURE_DIR", Some(Path.Combine(root, "artifacts", "mock-captures")))
                 ("GHCP_TEST_EGRESS_DIR", Some egressDirectory) ])
            (TimeSpan.FromMinutes 20.0)
            project
            "Release"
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
        runWithRestore root environment (TimeSpan.FromMinutes 20.0) Repo.SolutionFileName "Debug"
            [ "format"; Repo.SolutionFileName; "--verify-no-changes" ]

    /// Builds the net10.0 harness project that proves `.harness/*.fs` compiles for fsion's daemon.
    let buildHarness (root: string) (project: string) : Proc.ProcessResult =
        runWithRestore root environment (TimeSpan.FromMinutes 10.0) project "Release"
            [ "build"; project; "-c"; "Release"; "-warnaserror" ]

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
