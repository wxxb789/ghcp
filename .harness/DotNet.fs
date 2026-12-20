namespace Ghcp.Harness

module DotNet =

    open System
    open System.Collections.Concurrent
    open System.Collections.Generic
    open System.IO
    open System.Text.RegularExpressions
    open System.Xml
    open System.Xml.Linq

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
    let private pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
        else StringComparer.Ordinal
    let private restoreConfigs = ConcurrentDictionary<string, Lazy<Result<RestorePolicy.Config, RestorePolicy.Finding list>>>(pathComparer)
    let private restorePreflight = ConcurrentDictionary<string, Lazy<Result<HashSet<string> * RestorePolicy.Graph, RestorePolicy.Finding list>>>(pathComparer)
    let private fixturePreflight = ConcurrentDictionary<struct (string * (string * string) list), Lazy<RestorePolicy.Finding list>>()
    let private restoreGraphs = ConcurrentDictionary<struct (string * string * string option), Lazy<Result<RestorePolicy.Graph, RestorePolicy.Finding list>>>()

    let setRestoreConfigFile (path: string option) =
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
            let paths = HashSet<string>(projects |> Seq.map (fun path -> Path.GetFullPath(path, root)), pathComparer)
            match projects with
            | [] -> Ok(paths, RestorePolicy.combineGraphs [])
            | target :: _ as projects ->
                let cells =
                    matrix
                    |> List.map (fun (configuration, rid) -> async {
                        match RestorePolicy.checkGraph root environment target projects (Some configuration) (Some rid) config with
                        | Ok graph -> return Ok graph
                        | Error findings ->
                            let label = if rid = "" then configuration + "/neutral" else configuration + "/" + rid
                            return Error(findings |> List.map (fun finding -> { finding with Message = label + ": " + finding.Message })) })
                let results = Async.Parallel(cells, maxDegreeOfParallelism = min 4 Environment.ProcessorCount) |> Async.RunSynchronously
                match results |> Array.tryPick (function Error findings -> Some findings | Ok _ -> None) with
                | Some findings -> Error findings
                | None -> Ok(paths, results |> Array.choose (function Ok graph -> Some graph | Error _ -> None) |> Array.toList |> RestorePolicy.combineGraphs)

    let private findingsOnly = function
        | Ok _ -> []
        | Error findings -> findings

    /// Check the whole restore set before starting a gate or loading an analyzer. Cache the
    /// complete decision for the invocation (including a refusal), shared by all guard callers.
    let restorePolicyFindings (root: string) : RestorePolicy.Finding list =
        let root = normalizeRoot root
        restorePreflight.GetOrAdd(root, fun root -> lazy (checkAllRestoreInputs root MsBuild.securityMatrix)).Value
        |> findingsOnly

    /// A synthetic fixture can select only the configurations it exercises. This cache never
    /// authorizes a real restore; checkedRestore uses the full preflight or a target-specific graph.
    let restorePolicyFindingsForMatrix (root: string) (matrix: (string * string) list) : RestorePolicy.Finding list =
        if matrix.IsEmpty then invalidArg (nameof matrix) "expected at least one restore configuration"
        let root = normalizeRoot root
        fixturePreflight.GetOrAdd(struct (root, matrix), fun _ -> lazy (checkAllRestoreInputs root matrix |> findingsOnly)).Value

    let private rejected findings =
        ProcCapture.create 1 "" (String.Join(Environment.NewLine, List.map RestorePolicy.format findings)) false false

    let private solutionCovered root path (projects: HashSet<string>) =
        if not (pathComparer.Equals(path, Path.Combine(root, Repo.SolutionFileName))) then false
        else
            try
                use reader = XmlReader.Create(path, XmlReaderSettings(DtdProcessing = DtdProcessing.Prohibit))
                let solution = XDocument.Load reader
                let entries = solution.Descendants(XName.Get "Project") |> Seq.toArray
                entries.Length > 0 && (entries |> Array.forall (fun entry ->
                    let value = entry.Attribute(XName.Get "Path")
                    not (isNull value) && projects.Contains(Path.GetFullPath(value.Value, root))))
            with :? IOException | :? XmlException | :? UnauthorizedAccessException | :? ArgumentException -> false

    let private checkedGraph root fullPath configuration config =
        let checkTarget () =
            restoreGraphs.GetOrAdd(struct (root, fullPath, configuration), fun _ -> lazy (
                RestorePolicy.checkGraph root environment (Path.GetRelativePath(root, fullPath)) [] configuration None config)).Value

        match restorePreflight.TryGetValue root with
        | true, preflight ->
            match preflight.Value with
            | Error findings -> Error findings
            | Ok(projects, graph) when
                (configuration.IsNone || configuration = Some "Debug" || configuration = Some "Release")
                && (projects.Contains fullPath || solutionCovered root fullPath projects) -> Ok graph
            | Ok _ -> checkTarget ()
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
                | Ok graph -> run root timeout (RestorePolicy.restoreArguments fullPath configuration config graph)
                | Error findings -> rejected findings

    let restoreProject (root: string) (project: string) : Proc.ProcessResult =
        checkedRestore root project None (TimeSpan.FromMinutes 10.0)

    let restoreAnalyzerInputs (root: string) : (string * Proc.ProcessResult) list =
        match restorePolicyFindings root with
        | [] ->
            let rec restoreInOrder = function
                | [] -> []
                | (path, timeout) :: remaining ->
                    let result = checkedRestore root path None timeout
                    (path, result) :: (if result.ExitCode = 0 then restoreInOrder remaining else [])
            restoreInOrder
                [ Repo.SolutionFileName, TimeSpan.FromMinutes 15.0
                  ".harness/analyzers/Ghcp.HarnessAnalyzers.fsproj", TimeSpan.FromMinutes 10.0
                  (".harness/Ghcp.Harness.fsproj", TimeSpan.FromMinutes 10.0) ]
        | findings -> [ (Repo.SolutionFileName, rejected findings) ]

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
