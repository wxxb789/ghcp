namespace Ghcp.Harness

module DotNet =

    open System
    open System.Collections.Concurrent
    open System.IO

    let environment : (string * string option) list =
        [ "DOTNET_CLI_TELEMETRY_OPTOUT", Some "1"
          "TESTINGPLATFORM_TELEMETRY_OPTOUT", Some "1"
          "DOTNET_NOLOGO", Some "1"
          "DOTNET_SKIP_FIRST_TIME_EXPERIENCE", Some "1" ]

    let private run (root: string) (timeout: TimeSpan) (arguments: string list) : Proc.ProcessResult =
        Proc.runCapture root environment (Some timeout) "dotnet" arguments

    let mutable private restoreConfigFile = None
    let private pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
        else StringComparer.Ordinal
    let private restoreConfigs = ConcurrentDictionary<string, Lazy<Result<RestorePolicy.Config, RestorePolicy.Finding list>>>(pathComparer)
    let private restorePreflight = ConcurrentDictionary<string, Lazy<Result<RestorePolicy.Graph option, RestorePolicy.Finding list>>>(pathComparer)
    let private fixturePreflight = ConcurrentDictionary<struct (string * (string * string) list), Lazy<Result<RestorePolicy.Graph option, RestorePolicy.Finding list>>>()
    let private restoreGraphs = ConcurrentDictionary<struct (string * string * string option), Lazy<Result<RestorePolicy.Graph, RestorePolicy.Finding list>>>()

    let setRestoreConfigFile (path: string option) =
        RestoreSdkWorker.reset ()
        restoreConfigFile <- Option.map Path.GetFullPath path
        restoreConfigs.Clear()
        restorePreflight.Clear()
        fixturePreflight.Clear()
        restoreGraphs.Clear()

    let activeRestoreConfigFile () = restoreConfigFile

    let private normalizeRoot (root: string) = Path.GetFullPath root |> Path.TrimEndingDirectorySeparator

    let private checkedConfig root =
        restoreConfigs.GetOrAdd(root, fun root -> lazy (RestorePolicy.checkRepository root restoreConfigFile)).Value

    let private checkAllRestoreInputs root matrix =
        match checkedConfig root with
        | Error findings -> Error findings
        | Ok config ->
            let projects = Repo.enumerateSourceFiles root [] [ ".csproj"; ".fsproj" ]
            match projects with
            | [] -> Ok None
            | target :: _ -> RestorePolicy.checkMatrix root environment target projects matrix config

    let private findingsOnly = function
        | Ok _ -> []
        | Error findings -> findings

    let private preflight root =
        restorePreflight.GetOrAdd(root, fun root -> lazy (checkAllRestoreInputs root MsBuild.securityMatrix)).Value

    /// Share the restore policy decision and approved analyzer graph for the invocation.
    let restorePolicyFindings (root: string) : RestorePolicy.Finding list =
        preflight (normalizeRoot root) |> findingsOnly

    // Fixture matrices are separate from the repository-wide authorization. Their portable
    // graph can restore the isolated fixture without a second evaluation of the same inputs.
    let private fixturePolicy (root: string) (matrix: (string * string) list) =
        if matrix.IsEmpty then invalidArg (nameof matrix) "expected at least one restore configuration"
        let root = normalizeRoot root
        fixturePreflight.GetOrAdd(struct (root, matrix), fun _ -> lazy (checkAllRestoreInputs root matrix)).Value

    let restorePolicyFindingsForMatrix root matrix = fixturePolicy root matrix |> findingsOnly

    let private rejected findings =
        ProcCapture.create 1 "" (String.Join(Environment.NewLine, List.map RestorePolicy.format findings)) false false

    let private restoreGraph root timeout graph =
        match RestorePolicy.restore root environment timeout graph with
        | Ok result -> result
        | Error findings -> rejected findings

    let restoreFixtureInputs root matrix =
        let root = normalizeRoot root
        match fixturePolicy root matrix with
        | Ok(Some graph) -> Some(restoreGraph root (TimeSpan.FromMinutes 10.0) graph)
        | Ok None -> None
        | Error findings -> Some(rejected findings)

    let private checkedGraph root fullPath configuration config =
        let checkTarget () =
            restoreGraphs.GetOrAdd(struct (root, fullPath, configuration), fun _ -> lazy (
                RestorePolicy.checkGraph root environment (Path.GetRelativePath(root, fullPath)) [] configuration None config)).Value

        match restorePreflight.TryGetValue root with
        | true, checkedInputs -> checkedInputs.Value |> Result.bind (fun _ -> checkTarget ())
        | _ -> checkTarget ()

    let private checkedRestore (root: string) target configuration timeout : Proc.ProcessResult =
        let root = normalizeRoot root
        let fullPath = Path.GetFullPath(target, root)
        if not (File.Exists fullPath) then
            rejected [ { Rule = "SCAN.restore"; Path = target; Line = 0; Message = "restore input does not exist" } ]
        else
            match checkedConfig root with
            | Error findings -> rejected findings
            | Ok config ->
                match checkedGraph root fullPath configuration config with
                | Ok graph -> restoreGraph root timeout graph
                | Error findings -> rejected findings

    let restoreProject (root: string) (project: string) : Proc.ProcessResult =
        checkedRestore root project None (TimeSpan.FromMinutes 10.0)

    let restoreAnalyzerInputs (root: string) : (string * Proc.ProcessResult) list =
        let root = normalizeRoot root
        let result =
            match preflight root with
            | Ok(Some graph) -> restoreGraph root (TimeSpan.FromMinutes 15.0) graph
            | Ok None -> rejected [ { Rule = "SCAN.restore"; Path = Repo.SolutionFileName; Line = 0; Message = "no approved analyzer restore graph" } ]
            | Error findings -> rejected findings
        [ (Repo.SolutionFileName, result) ]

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

    /// Runs one test project with its own egress report directory and mock capture directory, both
    /// cleared first so stale files cannot pass the egress or capture guards.
    let test
        (root: string)
        (project: string)
        (filter: string option)
        (egressDirectory: string)
        (captureDirectory: string)
        : Proc.ProcessResult =
        if Directory.Exists egressDirectory then
            Directory.Delete(egressDirectory, recursive = true)

        Directory.CreateDirectory egressDirectory |> ignore

        if Directory.Exists captureDirectory then
            Directory.Delete(captureDirectory, recursive = true)

        Directory.CreateDirectory captureDirectory |> ignore

        let reportDirectory = EvidenceClauses.prepareReportDirectory root egressDirectory
        let arguments =
            [ "test"; project; "-c"; "Release"; "--results-directory"; reportDirectory; "--no-artifact-post-processing"; "--" ]
            @ EvidenceClauses.trxSwitches reportDirectory
            @ (match filter with
               | Some value when not (String.IsNullOrWhiteSpace value) ->
                   [ "--treenode-filter"; value ]
               | _ -> [])

        runWithRestore
            root
            (environment
             @ [ ("GHCP_MOCK_CAPTURE_DIR", Some captureDirectory)
                 ("GHCP_TEST_EGRESS_DIR", Some egressDirectory) ])
            (TimeSpan.FromMinutes 20.0)
            project
            "Release"
            arguments
        |> EvidenceClauses.recordReportOrigin root reportDirectory

    let publishWith
        (properties: string list)
        (root: string)
        (project: string)
        (rid: string)
        (outputDirectory: string)
        : Proc.ProcessResult =
        let arguments =
            [ "publish"; project; "-c"; "Release"; "-r"; rid; "--self-contained"; "-warnaserror"; "--no-restore"; "-o"; outputDirectory ]
            @ properties

        run root (TimeSpan.FromMinutes 40.0) arguments

    let publish (root: string) (project: string) (rid: string) (outputDirectory: string) : Proc.ProcessResult =
        publishWith [] root project rid outputDirectory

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
