namespace Ghcp.Harness

open System
open System.Diagnostics
open System.Collections.Generic
open System.IO
open System.IO.Pipes
open System.Security.Cryptography
open System.Text
open System.Text.Json
open System.Threading.Tasks
open AnalyzerHostSupport
open AnalyzerHostPlan

module AnalyzerHost =

    let private hostFinding message = finding "SCAN.host" ".harness/analyzers" message
    let private emptyIdentity : HostIdentity =
        { Roslyn = ""; RoslynPath = ""; RoslynCSharp = ""; RoslynCSharpPath = ""
          Fcs = ""; FcsPath = ""; Sdk = ""; RuntimeDir = "" }

    let private childMemory (outPath: string) : int64 * int64 =
        try
            if not (File.Exists outPath) then 0L, 0L
            else
                use document = JsonDocument.Parse(File.ReadAllText outPath)
                match HostJson.tryProperty "memory" document.RootElement with
                | Some memory ->
                    let read name =
                        match HostJson.tryProperty name memory with
                        | Some value when value.ValueKind = JsonValueKind.Number ->
                            match value.TryGetInt64() with
                            | true, parsed -> parsed
                            | _ -> 0L
                        | _ -> 0L
                    read "peakWorkingSetBytes", read "peakPrivateBytes"
                | None -> 0L, 0L
        with _ -> 0L, 0L

    let private loaderSources =
        [ "../ParsedText.fs"; "../PathText.fs"; "../HarnessList.fs"; "../RoslynSupport.fs"; "ParsedTextProducers.fs"
          "HostMemory.fs"; "FindingJson.fs"; "MetadataReferences.fs"; "ProjectCompilation.fs"; "FixtureCompilation.fs"; "RuleOperations.fs"; "TrustRules.fs"
          "PlatformRules.fs"; "SecretLogRules.fs"; "DependencyRules.fs"; "BannedRules.fs"; "ScrapeModel.fs"; "ScrapePrimitives.fs"
          "ScrapeCorpus.fs"; "ScrapeBody.fs"; "ScrapeChecks.fs"; "ScrapeRules.fs"; "ScanParityRules.fs"
          "SourceRules.fs"; "Plants.fs"; "SourceLiteralReport.fs"; "HostMain.fs" ]

    let private loaderSourceFiles root =
        let directory = Path.GetDirectoryName(normalizeMsBuildPath root AnalyzersProject)
        loaderSources |> List.map (normalizeMsBuildPath directory)

    let private packageAssemblies (assetsPath: string) (framework: string) =
        use document = JsonDocument.Parse(File.ReadAllText assetsPath)
        let root = document.RootElement
        let libraries = root.GetProperty("libraries")
        let folders = root.GetProperty("packageFolders").EnumerateObject() |> Seq.map (fun item -> item.Name) |> Seq.toList
        [ for library in root.GetProperty("targets").GetProperty(framework).EnumerateObject() do
              let details = libraries.GetProperty library.Name
              if HostJson.stringProperty "type" details = Some "package" then
                  let package = details.GetProperty("path").GetString()
                  let assets =
                      HostJson.tryProperty "runtime" library.Value
                      |> Option.orElseWith (fun () -> HostJson.tryProperty "compile" library.Value)
                  match assets with
                  | Some value ->
                      for asset in value.EnumerateObject() do
                          if Path.GetExtension asset.Name = ".dll" then
                              match folders |> List.tryPick (fun folder ->
                                  let path = Path.GetFullPath(Path.Combine(folder, package, asset.Name))
                                  if File.Exists path then Some path else None) with
                              | Some path -> yield path
                              | None -> failwithf "locked parser assembly is missing: %s / %s" library.Name asset.Name
                  | None -> () ]
        |> List.distinct

    let private sdkDirectory (roslynTargets: string) (version: string) =
        if not (Path.IsPathFullyQualified roslynTargets) || String.IsNullOrWhiteSpace version then
            Error "missing or invalid RoslynTargetsPath or NETCoreSdkVersion"
        else
            let roslyn = Path.TrimEndingDirectorySeparator(Path.GetFullPath roslynTargets)
            let sdk = Path.GetDirectoryName roslyn
            if not (String.IsNullOrEmpty sdk) && Path.GetFileName sdk = version && pathComparer.Equals(Path.GetFileName roslyn, "Roslyn") then
                Ok sdk
            else
                Error(sprintf "RoslynTargetsPath %s does not belong to SDK %s" roslynTargets version)

    let writeLoader root sdkDirectory runtimeDirectory assetsPath framework =
        let roslynCore = Path.Combine(sdkDirectory, "Roslyn", "bincore", "Microsoft.CodeAnalysis.dll")
        let roslynCSharp = Path.Combine(sdkDirectory, "Roslyn", "bincore", "Microsoft.CodeAnalysis.CSharp.dll")
        let fcsPath = Path.Combine(sdkDirectory, "FSharp", "FSharp.Compiler.Service.dll")
        let loggingPath = Path.Combine(runtimeDirectory, "Microsoft.Extensions.Logging.Abstractions.dll")
        for path in [ roslynCore; roslynCSharp; fcsPath; loggingPath ] do
            if not (File.Exists path) then failwithf "SDK assembly is missing: %s" path
        let packages = packageAssemblies assetsPath framework
        if packages.IsEmpty then failwith "no parser assemblies in restored analyzer assets"
        let references = [ "System.Net.ServerSentEvents"; roslynCore; roslynCSharp; loggingPath; "FSharp.Compiler.Service" ] @ packages
        let lines =
            [ for reference in references do yield sprintf "#r %s" (JsonSerializer.Serialize(reference))
              for file in loaderSourceFiles root do yield sprintf "#load %s" (JsonSerializer.Serialize(file))
              yield "let exitCode = Ghcp.Harness.HostMain.run (fsi.CommandLineArgs |> Array.skip 1)"
              yield "exit exitCode" ]
        String.Join("\n", lines) + "\n", fcsPath :: references

    let private checkSdk path roslynTargets version (identity: HostIdentity) =
        let validPath actual expected = not (String.IsNullOrWhiteSpace actual) && samePath actual expected
        try
            match sdkDirectory roslynTargets version with
            | Error message -> [ finding "SCAN.sdk-mismatch" path message ]
            | Ok sdk when
                identity.Sdk = version
                && not (String.IsNullOrWhiteSpace identity.Roslyn)
                && not (String.IsNullOrWhiteSpace identity.RoslynCSharp)
                && not (String.IsNullOrWhiteSpace identity.Fcs)
                && not (String.IsNullOrWhiteSpace identity.RuntimeDir)
                && validPath identity.RoslynPath (Path.Combine(sdk, "Roslyn", "bincore", "Microsoft.CodeAnalysis.dll"))
                && validPath identity.RoslynCSharpPath (Path.Combine(sdk, "Roslyn", "bincore", "Microsoft.CodeAnalysis.CSharp.dll"))
                && validPath identity.FcsPath (Path.Combine(sdk, "FSharp", "FSharp.Compiler.Service.dll")) -> []
            | Ok sdk ->
                [ finding "SCAN.sdk-mismatch" path
                    (sprintf "expected SDK %s; host SDK %s loaded Roslyn %s, C# %s and FCS %s"
                        sdk identity.Sdk identity.RoslynPath identity.RoslynCSharpPath identity.FcsPath) ]
        with ex -> [ finding "SCAN.sdk-mismatch" path ex.Message ]

    let checkHostIdentity (_root: string) (query: ProjectQuery option) (identity: HostIdentity) =
        match query with
        | None -> [ finding "SCAN.sdk-mismatch" AnalyzersProject "no query supplied SDK metadata" ]
        | Some value ->
            let read name = value.Properties.TryFind name |> Option.defaultValue ""
            checkSdk value.RelativePath (read "RoslynTargetsPath") (read "NETCoreSdkVersion") identity

    let private responseFindings (root: JsonElement) : HostFinding list =
        [ for item in root.GetProperty("findings").EnumerateArray() ->
              { Rule = item.GetProperty("rule").GetString()
                Path = item.GetProperty("path").GetString()
                Line = item.GetProperty("line").GetInt32()
                Message = item.GetProperty("message").GetString() } ]

    let private readResponse (outPath: string) exitCode (output: string) : Result<HostFinding list * HostIdentity * JsonElement option, HostFinding list> =
        if not (File.Exists outPath) then
            Error [ hostFinding (sprintf "analyzer host produced no out.json (exit %d): %s" exitCode output) ]
        else
            try
                use document = JsonDocument.Parse(File.ReadAllText outPath)
                let root = document.RootElement
                if root.GetProperty("schema").GetInt32() <> 1 then failwith "unknown analyzer host output schema"
                let findings = responseFindings root
                let host = root.GetProperty("host")
                let read name = HostJson.stringOr name "" host
                let identity : HostIdentity =
                    { Roslyn = read "roslyn"; RoslynPath = read "roslynPath"
                      RoslynCSharp = read "roslynCSharp"; RoslynCSharpPath = read "roslynCSharpPath"
                      Fcs = read "fcs"; FcsPath = read "fcsPath"; Sdk = read "sdk"; RuntimeDir = read "runtimeDir" }
                let findings =
                    match HostJson.stringProperty "failure" root with
                    | Some message -> hostFinding message :: findings
                    | None when exitCode <> 0 -> hostFinding (sprintf "analyzer host exited %d: %s" exitCode output) :: findings
                    | None -> findings
                let payload =
                    HostJson.tryProperty "sourceLiteral" root
                    |> Option.orElseWith (fun () -> HostJson.tryProperty "results" root)
                    |> Option.map (fun element -> element.Clone())
                Ok(findings, identity, payload)
            with ex -> Error [ hostFinding (sprintf "analyzer host output parse failed: %s" ex.Message) ]

    let readChildOutput outPath exitCode output =
        readResponse outPath exitCode output |> Result.map (fun (findings, identity, _) -> findings, identity)

    type private ServerMemory() =
        member val Requests = ResizeArray<AnalyzerRequestMemory>()
        member this.Record(sample: AnalyzerRequestMemory) = this.Requests.Add sample
        member this.Snapshot(root: string, kind: string) : AnalyzerServerMemory =
            let requests = List.ofSeq this.Requests
            { Root = root
              Kind = kind
              Requests = requests
              PeakWorkingSetBytes = requests |> List.fold (fun peak item -> max peak item.PeakWorkingSetBytes) 0L
              PeakPrivateBytes = requests |> List.fold (fun peak item -> max peak item.PeakPrivateBytes) 0L }

    type private Server =
        { Pipe: NamedPipeServerStream
          Child: Proc.ChildProcess
          Directory: string
          LoaderPath: string
          LoaderReferences: string list
          SdkDirectory: string
          Memory: ServerMemory }

    let private csharp = "csharp"
    let private fsharp = "fsharp"
    let private serverPools =
        [ csharp, Dictionary<string, Server>(pathComparer)
          fsharp, Dictionary<string, Server>(pathComparer) ]
        |> Map.ofList
    let private serverKind guard =
        if isScrapeGuard guard || guard = "scrape-inputs" then fsharp else csharp
    let private stoppedServers = ResizeArray<AnalyzerServerMemory>()
    let private serverGate = obj()

    let private serverOutput (child: Proc.ChildProcess) =
        if File.Exists child.LogPath then
            use stream = new FileStream(child.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
            use reader = new StreamReader(stream)
            reader.ReadToEnd()
        else ""

    let private stopServer root kind =
        let servers = serverPools.[kind]
        match servers.TryGetValue root with
        | false, _ -> ()
        | true, server ->
            servers.Remove root |> ignore
            stoppedServers.Add(server.Memory.Snapshot(root, kind))
            server.Pipe.Dispose()
            Proc.stopChild server.Child
            File.Delete server.Child.LogPath
            Directory.Delete(server.Directory, true)

    do
        AppDomain.CurrentDomain.ProcessExit.Add(fun _ ->
            lock serverGate (fun () ->
                for KeyValue(kind, servers) in serverPools do
                    for root in List.ofSeq servers.Keys do
                        try stopServer root kind with :? IOException -> ()))

    let beginInvocation configFile =
        lock serverGate (fun () ->
            for KeyValue(kind, servers) in serverPools do
                for root in List.ofSeq servers.Keys do stopServer root kind
            stoppedServers.Clear()
            setRestoreConfigFile configFile)

    let private startServer root kind sdk assets framework =
        let directory = Directory.CreateTempSubdirectory("ghcp-scan-").FullName
        // Unix also includes the temp directory and CoreFxPipe_ in its socket path limit.
        let pipeName = "g-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6))
        let pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous ||| PipeOptions.CurrentUserOnly)
        let mutable child = None
        try
            let loaderPath = Path.Combine(directory, "loader.fsx")
            let probe = Path.Combine(directory, "runtime.fsx")
            File.WriteAllText(probe, "System.Console.WriteLine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory())\n")
            let runtime = Proc.runCapture root DotNet.environment (Some(TimeSpan.FromMinutes 1.0)) "dotnet" [ "fsi"; "--quiet"; probe ]
            if runtime.ExitCode <> 0 || runtime.Truncated then
                failwithf "could not identify FSI runtime (exit %d): %s" runtime.ExitCode runtime.Stderr
            let runtimeDirectory = Output.nonEmptyLines runtime.Stdout |> Array.exactlyOne
            let loader, references = writeLoader root sdk runtimeDirectory assets framework
            File.WriteAllText(loaderPath, loader)
            let proc = Proc.startBackgroundLogged root "analyzer-host" DotNet.environment "dotnet"
                           [ "fsi"; "--quiet"; loaderPath; "--server"; directory; pipeName; kind ]
            child <- Some proc
            let connected = pipe.WaitForConnectionAsync()
            let exited = proc.Process.WaitForExitAsync()
            Task.WhenAny(connected, exited).WaitAsync(TimeSpan.FromMinutes 3.0).GetAwaiter().GetResult() |> ignore
            if not pipe.IsConnected then failwithf "analyzer host exited before connecting: %s" (serverOutput proc)
            let server = { Pipe = pipe; Child = proc; Directory = directory; LoaderPath = loaderPath
                           LoaderReferences = references; SdkDirectory = sdk; Memory = ServerMemory() }
            serverPools.[kind].[root] <- server
            server
        with _ ->
            pipe.Dispose()
            for proc in Option.toList child do
                Proc.stopChild proc
                File.Delete proc.LogPath
            Directory.Delete(directory, true)
            reraise ()

    let private getServer root kind sdk assets framework =
        match serverPools.[kind].TryGetValue root with
        | true, server when samePath server.SdkDirectory sdk && not server.Child.Process.HasExited -> server
        | true, _ ->
            stopServer root kind
            startServer root kind sdk assets framework
        | _ -> startServer root kind sdk assets framework

    // Plans and replies use fixed files and one pipe. Only preparation outside this lock can overlap.
    let private withServer root kind sdk assets framework run =
        lock serverGate (fun () ->
            try run (getServer root kind sdk assets framework)
            with _ ->
                stopServer root kind
                reraise ())

    let private requestWith (timeout: TimeSpan) (server: Server) (label: string) send =
        let outPath = Path.Combine(server.Directory, "out.json")
        File.Delete outPath
        use writer = new BinaryWriter(server.Pipe, Encoding.UTF8, true)
        use reader = new BinaryReader(server.Pipe, Encoding.UTF8, true)
        send writer
        writer.Flush()
        let watch = Stopwatch.StartNew()
        let status = Task.Run<int>(fun () -> reader.ReadInt32()).WaitAsync(timeout).GetAwaiter().GetResult()
        let wallMs = watch.ElapsedMilliseconds
        let workingSet, privateBytes = childMemory outPath
        server.Memory.Record
            { Label = label
              WallMs = wallMs
              PeakWorkingSetBytes = workingSet
              PeakPrivateBytes = privateBytes }
        outPath, status

    let private request server label send = requestWith (TimeSpan.FromMinutes 5.0) server label send

    /// Peak memory of every analyzer child this invocation started, the live one included.
    let memoryReport () : AnalyzerServerMemory list =
        lock serverGate (fun () ->
            let live =
                [ for KeyValue(kind, servers) in serverPools do
                      for KeyValue(root, server) in servers do
                          yield server.Memory.Snapshot(root, kind) ]
            live @ List.ofSeq stoppedServers)

    let private runServerRequest root (server: Server) (planJson: string) (plants: bool option) (label: string) =
        try
            File.WriteAllText(Path.Combine(server.Directory, "msbuild.json"), planJson)
            let outPath, status = request server label (fun writer ->
                match plants with
                | None -> writer.Write 1
                | Some enabled ->
                    writer.Write 4
                    writer.Write enabled)
            readResponse outPath status (if status = 0 then "" else serverOutput server.Child)
        with ex ->
            let output = serverOutput server.Child
            stopServer root (serverKind label)
            Error [ hostFinding (sprintf "analyzer host request failed: %s %s" ex.Message output) ]

    let private checkedGit (result: ProcCapture) =
        if result.Truncated then failwith "Git output was truncated"
        result

    let private resolveCommit root reference =
        let result = Proc.runCaptureIn root "git" [ "rev-parse"; "--verify"; "--end-of-options"; reference + "^{commit}" ] |> checkedGit
        if result.ExitCode = 0 then Output.nonEmptyLines result.Stdout |> Array.exactlyOne |> Some else None

    let private mergeBase root commit =
        let result = Proc.runCaptureIn root "git" [ "merge-base"; "--end-of-options"; "HEAD"; commit ] |> checkedGit
        if result.ExitCode <> 0 then failwithf "could not resolve merge base: %s" result.Stderr
        Output.nonEmptyLines result.Stdout |> Array.exactlyOne

    let originMergeBase root =
        match resolveCommit root "origin/main" with
        | Some commit -> mergeBase root commit
        | None -> failwith "could not resolve origin/main to a commit"

    let private evidenceBase root =
        let configured = Environment.GetEnvironmentVariable "GHCP_EVIDENCE_BASE"
        let commit =
            if String.IsNullOrWhiteSpace configured then resolveCommit root "origin/main" |> Option.orElseWith (fun () -> resolveCommit root "main")
            else resolveCommit root configured
        match commit with
        | None -> failwith "could not resolve GHCP_EVIDENCE_BASE, origin/main or main to an evidence commit"
        | Some commit -> mergeBase root commit

    let private readBase root revision (paths: string list) =
        let listed =
            Proc.runCaptureBounded
                Proc.RepoListingCaptureBytes
                root
                []
                (Some(TimeSpan.FromSeconds 120.0))
                "git"
                [ "ls-tree"; "-r"; "-z"; "--name-only"; "--end-of-options"; revision ]
            |> checkedGit
        if listed.ExitCode <> 0 then failwithf "could not list base manifests: %s" listed.Stderr
        let existing = GitZ.records (GitZOutput.fromCapture listed) |> List.map RepoPath.value |> Set.ofList
        [ for path in paths do
              if existing.Contains path then
                  let result = Proc.runCaptureIn root "git" [ "show"; "--end-of-options"; revision + ":" + path ] |> checkedGit
                  if result.ExitCode <> 0 then failwithf "could not read base %s: %s" path result.Stderr
                  yield path, result.Stdout ] |> Map.ofList

    let readRevisionFile root revision path = (readBase root revision [ path ]).TryFind path

    let private readManifestBase repoRoot scanRoot fixtureMode (paths: string list) =
        if fixtureMode then
            [ for path in paths do
                  let file = Path.Combine(scanRoot, ".harness", "base", path)
                  if File.Exists file then yield path, File.ReadAllText file ] |> Map.ofList
        else readBase repoRoot (evidenceBase repoRoot) paths

    let private bannedManifests = [ "BannedSymbols.txt"; "tests/BannedSymbols.txt" ]
    let private scrapeManifests = [ "scrape-waivers.json"; "parser-primitives.json"; "parser-primitives-planned.json" ]
    let private isBanned guard = guard = "banned" || guard = "banned-api"
    let mutable private selfTestCases : string list = []
    let setSelfTestCases (cases: string list) = selfTestCases <- cases

    let private cellSelection : (string * string) list option ref = ref None

    /// Restrict a repository C# scan to the build cells one CI job owns. `None` scans the whole matrix,
    /// which stays the default; a selection that matches nothing fails instead of scanning nothing.
    let setCells (cells: (string * string) list option) = cellSelection.Value <- cells

    let private guardMatrix (guard: string) (fixtureMode: bool) : (string * string) list =
        if fixtureMode then [ ("Debug", "") ]
        elif guard = "source-literal-guard" then [ ("Release", "") ]
        elif isBanned guard then MsBuild.securityMatrix
        else [ "Debug", ""; "Release", "" ] @ tier1Matrix

    /// The cells this invocation compiles and analyzes. Every evaluated cell is still audited by the
    /// coverage check, which reads the whole matrix from the plan.
    let private selectedMatrix (guard: string) (fixtureMode: bool) : (string * string) list =
        let matrix = guardMatrix guard fixtureMode
        match cellSelection.Value with
        | None -> matrix
        | Some cells ->
            match matrix |> List.filter (fun cell -> List.contains cell cells) with
            | [] -> failwithf "%s scans none of the evaluated cells %A" guard cells
            | selected -> selected

    let private collectProjects root fixtureMode guard (initial: string list) =
        let findings = ResizeArray<HostFinding>()
        let suppressions = ResizeArray<HostFinding>()
        let projects = ResizeArray<ProjectQuery>()
        // Evaluate every cell of the guard's matrix: the coverage check needs the union of compiled
        // sources across the whole matrix even when only some cells are built here.
        let matrix = guardMatrix guard fixtureMode
        // Parallelize independent projects. Cells of one project may write the same SDK-generated
        // paths, so snapshot them in order; only the subsequent DFS orders compilation references.
        initial
        |> parallelMap (fun path ->
            for configuration, rid in matrix do
                queryProject root configuration rid path |> ignore)
        |> ignore
        for configuration, rid in matrix do
            let complete = HashSet<string>(pathComparer)
            let active = HashSet<string>(pathComparer)
            let rec visit path =
                let relative = relativePath root path
                if complete.Contains path then ()
                elif not (active.Add path) then
                    findings.Add(finding "SCAN.host" relative "cycle in evaluated ProjectReference items")
                elif not (String.Equals(Path.GetExtension path, ".csproj", StringComparison.OrdinalIgnoreCase)) then
                    findings.Add(finding "SCAN.host" relative "the C# scan cannot compile this evaluated project reference")
                else
                    match ensureRestored root relative with
                    | Error message -> findings.Add(finding "SCAN.restore" relative message)
                    | Ok() ->
                        match queryProject root configuration rid path with
                        | Error message -> findings.Add(finding "SCAN.host" relative message)
                        | Ok project ->
                            if isBanned guard && not fixtureMode then
                                match evaluatedBannedSuppressions root relative configuration rid with
                                | Ok hits -> suppressions.AddRange hits
                                | Error message -> findings.Add(finding "SCAN.host" relative message)
                            for reference in project.ProjectReferences do visit reference
                            for _, projectReference, sourceTarget, _ in project.References do
                                if sourceTarget = "ProjectReference" then projectReference |> Option.iter visit
                            projects.Add project
                    active.Remove path |> ignore
                    complete.Add path |> ignore
            for fullPath in initial do visit fullPath
        List.ofSeq projects, List.ofSeq findings |> List.distinct, List.ofSeq suppressions

    let private owningRepo (scanRoot: string) =
        let hasHarness root = File.Exists(Path.Combine(root, AnalyzersProject))
        match Repo.tryFindRootFrom scanRoot |> Option.filter hasHarness with
        | Some root -> root
        | None -> Repo.repoRoot ()

    type private PreparedScan =
        { Projects: ProjectQuery list
          Suppressions: HostFinding list
          WritePlan: Utf8JsonWriter -> Server -> unit }

    let private prepareScan (scanRoot: string) (repoRoot: string) (guard: string) =
        try
            let fixtureMode = not (samePath repoRoot scanRoot)
            let nodes = if isScrapeGuard guard then [] else loadProjectNodes repoRoot
            let files = buildFilePlans repoRoot scanRoot fixtureMode nodes guard
            let roots =
                if fixtureMode && (not (isBanned guard) || List.exists (fun file -> file.Kind = "cs") files) then
                    let owners = files |> List.choose (fun file -> file.Owner) |> Set.ofList
                    nodes |> List.filter (fun node -> owners.Contains node.RelativePath)
                elif isBanned guard || guard = "dependency-guard" then nodes
                else nodes |> List.filter (fun node -> includeForGuard guard (node.DirectoryRelative + "/probe.cs") "cs")
            let restoreFindings =
                ensureHarnessRestored repoRoot
                @ [ for node in roots do
                        match ensureRestored repoRoot node.RelativePath with
                        | Ok() -> ()
                        | Error message -> yield finding "SCAN.restore" node.RelativePath message ]
            if not restoreFindings.IsEmpty then Error restoreFindings
            else
                let evaluated, queryFindings, suppressions = collectProjects repoRoot fixtureMode guard (roots |> List.map (fun node -> node.FullPath))
                let selected = selectedMatrix guard fixtureMode
                let projects = evaluated |> List.filter (fun project -> List.contains (project.Configuration, project.Rid) selected)
                // Coverage is matrix-wide: a file only the other cells compile is not a host problem.
                let matrixSources =
                    if fixtureMode then
                        []
                    else
                        [ for project in evaluated do
                              for fullPath, _, _ in project.CompileFiles -> fullPath ]
                        |> List.distinct
                let findings = ResizeArray<HostFinding>(queryFindings)
                if guard = "scan-host" && roots.IsEmpty then
                    findings.Add(finding "SCAN.host" "src/Ghcp" "no project is available for the host scan")
                let files =
                    if fixtureMode then files
                    else
                        let seen = HashSet<string>(files |> Seq.map (fun file -> file.FullPath), pathComparer)
                        files
                        @ [ for project in projects do
                                for fullPath, relative, generated in project.CompileFiles do
                                    if not generated && includeForGuard guard relative "cs" && seen.Add fullPath then
                                        yield
                                            { FullPath = fullPath; RelativePath = relative; Area = firstSegment relative
                                              Kind = "cs"; Owner = Some project.RelativePath; IsPlatformFile = isPlatformFile relative } ]
                let fsProjects =
                    [ if isScrapeGuard guard then
                          let query project =
                              [ for configuration in [ "Debug"; "Release" ] -> project, queryFSharpProject repoRoot project configuration [] ]
                          for jobs in parallelMap query [ HarnessProject; AnalyzersProject ] do
                              for project, result in jobs do
                                  match result with
                                  | Ok inputs -> yield inputs
                                  | Error message -> findings.Add(finding "SCAN.host" project message) ]
                    |> List.distinct
                let files =
                    if fixtureMode then files
                    else
                        let seen = HashSet<string>(files |> Seq.map (fun file -> file.FullPath), pathComparer)
                        files @ [ for project in fsProjects do
                                      for fullPath in project.SdkGeneratedFiles do
                                          if seen.Add fullPath then
                                              yield { FullPath = fullPath; RelativePath = relativePath repoRoot fullPath
                                                      Area = ""; Kind = "fs"; Owner = None; IsPlatformFile = false } ]
                let bannedBase = if isBanned guard then readManifestBase repoRoot scanRoot fixtureMode bannedManifests else Map.empty
                let scrapeBase =
                    if isScrapeGuard guard then
                        readManifestBase repoRoot scanRoot fixtureMode
                            (if fixtureMode then scrapeManifests else scrapeManifests |> List.map (fun path -> ".harness/" + path))
                        |> Map.toList |> List.map (fun (path, contents) -> Path.GetFileName path, contents) |> Map.ofList
                    else Map.empty
                if findings.Count > 0 then Error (List.ofSeq findings @ suppressions)
                else
                    Ok { Projects = projects
                         Suppressions = suppressions
                         WritePlan = fun writer server ->
                             writePlan writer repoRoot scanRoot guard fixtureMode projects files
                                 bannedBase scrapeBase fsProjects selfTestCases matrixSources server.LoaderPath server.LoaderReferences }
        with ex -> Error [ hostFinding ex.Message ]

    let private finishScan root roslynPath sdkVersion prepared identity rules =
        let sdkFindings = checkSdk AnalyzersProject roslynPath sdkVersion identity
        let projectFindings = prepared.Projects |> List.collect (fun project -> checkHostIdentity root (Some project) identity)
        sdkFindings @ projectFindings @ prepared.Suppressions @ rules |> List.distinct

    let private selectedSdk root =
        match analyzerSdk root with
        | Error message -> Error [ hostFinding message ]
        | Ok(roslynPath, sdkVersion, assets, framework) ->
            match sdkDirectory roslynPath sdkVersion with
            | Error message -> Error [ finding "SCAN.sdk-mismatch" AnalyzersProject message ]
            | Ok sdk -> Ok(roslynPath, sdkVersion, sdk, assets, framework)

    let private runPreparedScan scanRoot repoRoot guard =
        match prepareScan scanRoot repoRoot guard with
        | Error failures -> failures, None
        | Ok prepared ->
            match selectedSdk repoRoot with
            | Error failures -> failures, None
            | Ok(roslynPath, sdkVersion, sdk, assets, framework) ->
                let response =
                    withServer repoRoot (serverKind guard) sdk assets framework (fun server ->
                        let plan = HostJson.encode (fun writer -> prepared.WritePlan writer server)
                        runServerRequest repoRoot server plan None guard)
                match response with
                | Error failures -> failures @ prepared.Suppressions, None
                | Ok(rules, identity, _) ->
                    finishScan repoRoot roslynPath sdkVersion prepared identity rules, Some identity

    let batchGuards = [ "platform-guard"; "dependency-guard"; "secret-log-guard"; "trust-guard"; "banned-api" ]

    /// Retain each capture's exact evaluated input plan and output, while the child shares each cell.
    /// A capture is an id, a guard and a scan root: a fixture family names one guard once per tree, so
    /// findings come back by id instead of by guard name.
    let scanPlans root label captures =
        let plans, errors =
            captures |> List.fold (fun (plans, errors) (id, guard, scanRoot) ->
                match prepareScan scanRoot root guard with
                | Ok plan -> (id, guard, plan) :: plans, errors
                | Error findings -> plans, Map.add id findings errors) ([], Map.empty)
        let plans = List.rev plans
        let fail remaining failures errors =
            remaining |> List.fold (fun state (id, _, plan) ->
                Map.add id (failures @ plan.Suppressions) state) errors
        if plans.IsEmpty then errors
        else
            try
                match selectedSdk root with
                | Error failures -> fail plans failures errors
                | Ok(roslynPath, sdkVersion, sdk, assets, framework) ->
                    withServer root csharp sdk assets framework (fun server ->
                        let json =
                            HostJson.encode (fun writer ->
                                writer.WriteStartArray()
                                for _, _, plan in plans do plan.WritePlan writer server
                                writer.WriteEndArray())
                        File.WriteAllText(Path.Combine(server.Directory, "msbuild.json"), json)
                        let timeout = TimeSpan.FromMinutes(5.0 * float plans.Length)
                        let outPath, status = requestWith timeout server label (fun writer -> writer.Write 6)
                        let failKnown identity failures errors =
                            plans |> List.fold (fun state (id, _, plan) ->
                                Map.add id (finishScan root roslynPath sdkVersion plan identity failures) state) errors
                        match readResponse outPath status (if status = 0 then "" else serverOutput server.Child) with
                        | Error failures -> fail plans failures errors
                        | Ok((_ :: _ as failures), identity, _) -> failKnown identity failures errors
                        | Ok([], _, None) -> fail plans [ hostFinding "C# batch response has no results" ] errors
                        | Ok([], identity, Some payload) ->
                            let items = List.ofSeq (payload.EnumerateArray())
                            if items.Length <> plans.Length then
                                fail plans [ hostFinding (sprintf "C# batch returned %d results for %d plans" items.Length plans.Length) ] errors
                            else
                                List.indexed plans
                                |> List.fold (fun state (index, (id, _, plan)) ->
                                    let findings =
                                        try
                                            let response = items.[index]
                                            match HostJson.stringProperty "failure" response with
                                            | Some message -> finishScan root roslynPath sdkVersion plan identity [ hostFinding message ]
                                            | None -> finishScan root roslynPath sdkVersion plan identity (responseFindings response)
                                        with ex -> finishScan root roslynPath sdkVersion plan identity [ hostFinding ex.Message ]
                                    Map.add id findings state) errors)
            with ex -> fail plans [ hostFinding ex.Message ] errors

    /// Retain each guard's exact evaluated input plan and output, while the child shares each cell.
    let scanBatch root guards =
        scanPlans root "csharp-guards" [ for guard in guards -> guard, guard, root ]

    /// Analyze the current or pinned historical checkout using this invocation's existing SDK host.
    let inspectSourceLiteral root scanRoot plants =
        try
            let guard = "source-literal-guard"
            let product = "src/Ghcp/Ghcp.csproj"
            let testProject path = firstSegment path = "tests"
            let inputProjects = loadProjectNodes scanRoot |> List.filter (fun node -> node.RelativePath = product || testProject node.RelativePath)
            let policyFindings = DotNet.restorePolicyFindings root
            if not policyFindings.IsEmpty then
                Error [ for item in policyFindings -> { Rule = item.Rule; Path = item.Path; Line = item.Line; Message = item.Message } ]
            elif not (List.exists (fun (node: ProjectNode) -> node.RelativePath = product) inputProjects) then
                Error [ hostFinding ("no project available for " + guard + ": " + product) ]
            else
                match analyzerSdk root with
                | Error message -> Error [ hostFinding message ]
                | Ok(roslynPath, sdkVersion, assets, framework) ->
                    match sdkDirectory roslynPath sdkVersion with
                    | Error message -> Error [ finding "SCAN.sdk-mismatch" AnalyzersProject message ]
                    | Ok sdk ->
                        let projects, failures, _ = collectProjects scanRoot false guard (inputProjects |> List.map (fun (node: ProjectNode) -> node.FullPath))
                        if not failures.IsEmpty then Error failures
                        else
                            let inScope project = project = product || testProject project
                            let seen = HashSet<string>(pathComparer)
                            let files =
                                [ for project in projects do
                                      if inScope project.RelativePath then
                                          for full, relative, generated in project.CompileFiles do
                                              if not generated && (testProject relative || includeForGuard "scan-host" relative "cs") && seen.Add full then
                                                  yield { FullPath = full; RelativePath = relative; Area = firstSegment relative
                                                          Kind = "cs"; Owner = Some project.RelativePath; IsPlatformFile = isPlatformFile relative } ]
                            let response =
                                withServer root csharp sdk assets framework (fun server ->
                                    let plan = writePlanJson root scanRoot guard false projects files Map.empty Map.empty [] [] [] server.LoaderPath server.LoaderReferences
                                    runServerRequest root server plan (Some plants) guard)
                            match response with
                            | Error failures -> Error failures
                            | Ok(findings, identity, payload) ->
                                let identities =
                                    checkSdk AnalyzersProject roslynPath sdkVersion identity
                                    @ (projects |> List.collect (fun project -> checkHostIdentity root (Some project) identity))
                                match List.distinct (identities @ findings), payload with
                                | (_ :: _ as failures), _ -> Error failures
                                | [], None -> Error [ hostFinding "source-literal response has no report" ]
                                | [], Some report ->
                                    let sdkPlant =
                                        if plants then
                                            let current = projects |> List.find (fun project -> project.RelativePath = product)
                                            let path = Path.Combine(root, "planted-wrong-sdk", "Roslyn")
                                            let changed = { current with Properties = current.Properties.Add("RoslynTargetsPath", path) }
                                            let result = checkHostIdentity root (Some changed) identity
                                            Some (result |> List.exists (fun item -> item.Rule = "SCAN.sdk-mismatch"), result |> List.map _.Message |> String.concat "; ")
                                        else None
                                    Ok(report, sdkPlant)
        with ex -> Error [ hostFinding ex.Message ]

    let private checkInputs root scanRoot guard csharp files fsharp =
        match analyzerSdk root with
        | Error message -> [ hostFinding message ]
        | Ok(roslyn, version, assets, framework) ->
            match sdkDirectory roslyn version with
            | Error message -> [ hostFinding message ]
            | Ok sdk ->
                let response =
                    withServer root (serverKind guard) sdk assets framework (fun server ->
                        let plan = writePlanJson scanRoot scanRoot guard false csharp files Map.empty Map.empty fsharp [] [] server.LoaderPath server.LoaderReferences
                        runServerRequest root server plan None guard)
                match response with
                | Ok(findings, identity, _) -> checkSdk AnalyzersProject roslyn version identity @ findings
                | Error findings -> findings

    /// Exercise the actual analyzer inputs without evaluating unrelated projects or starting another host.
    let checkFSharpInputs root files projects = checkInputs root root "scrape-inputs" [] files projects

    let checkCSharpInputs root scanRoot guard projects = checkInputs root scanRoot guard projects [] []

    let private runScanWithIdentity (root: string) (guard: string) =
        try
            let scanRoot = Path.GetFullPath root
            let repoRoot = owningRepo scanRoot
            match DotNet.restorePolicyFindings repoRoot with
            | [] -> runPreparedScan scanRoot repoRoot guard
            | errors ->
                errors |> List.map (fun item ->
                    { Rule = item.Rule; Path = item.Path; Line = item.Line; Message = item.Message }), None
        with ex -> [ hostFinding ex.Message ], None

    let scan (root: string) (guard: string) = runScanWithIdentity root guard |> fst

    let scanHost (root: string) =
        let findings, identity = runScanWithIdentity root "scan-host"
        findings, Option.defaultValue emptyIdentity identity

    let checkParityComments root inputPath outputPath =
        File.Delete outputPath
        try
            match analyzerSdk root with
            | Error message -> Error message
            | Ok(roslyn, version, assets, framework) ->
                match sdkDirectory roslyn version with
                | Error message -> Error message
                | Ok sdk ->
                    withServer root csharp sdk assets framework (fun server ->
                        let _, status = request server "parity" (fun writer ->
                            writer.Write 3
                            writer.Write (inputPath: string)
                            writer.Write (outputPath: string))
                        if status = 0 && File.Exists outputPath then Ok()
                        else Error(sprintf "analyzer parity host exited %d: %s" status (serverOutput server.Child)))
        with ex -> Error ex.Message

    let private readLoadOrder root (scriptFile: Server -> string) =
        try
            match analyzerSdk root with
            | Error message -> Error message
            | Ok(roslyn, version, assets, framework) ->
                match sdkDirectory roslyn version with
                | Error message -> Error message
                | Ok sdk ->
                    withServer root fsharp sdk assets framework (fun server ->
                        let scriptPath = scriptFile server
                        let outPath, status = request server "load-order" (fun writer -> writer.Write 2; writer.Write scriptPath)
                        if status <> 0 then Error(serverOutput server.Child)
                        else
                            use document = JsonDocument.Parse(File.ReadAllText outPath)
                            Ok [ for value in document.RootElement.EnumerateArray() -> value.GetString() ])
        with ex -> Error ex.Message

    let readManifestLoads root scriptPath = readLoadOrder root (fun _ -> scriptPath)

    let readLoaderLoads root = readLoadOrder root (fun server -> server.LoaderPath)

    /// Parses Markdown files through the analyzer child, which references Markdig. The scanner tree
    /// may be a fixture root; the host resolves the repository from the owning harness files.
    let parseMarkdown (scanRoot: string) (files: string list) : Result<string, string> =
        if files.IsEmpty then
            Ok """{"schema":1,"files":[]}"""
        else
            try
                let scan = Path.GetFullPath scanRoot
                let repoRoot = owningRepo scan

                match analyzerSdk repoRoot with
                | Error message -> Error message
                | Ok(roslynPath, sdkVersion, assets, framework) ->
                    match sdkDirectory roslynPath sdkVersion with
                    | Error message -> Error message
                    | Ok sdk ->
                        withServer repoRoot csharp sdk assets framework (fun server ->
                            let outPath, status =
                                request server "markdown" (fun writer ->
                                    writer.Write 5
                                    writer.Write files.Length

                                    for file in files do
                                        writer.Write file)

                            if status <> 0 then Error(serverOutput server.Child)
                            elif not (File.Exists outPath) then Error "analyzer Markdown parse wrote no output"
                            else Ok(File.ReadAllText outPath))
            with ex -> Error ex.Message

    let scrapeBaseline (root: string) : int =
        let findings, host = runScanWithIdentity root "scrape-guard-baseline"
        let relative = ".harness/scrape-waivers.json"
        let baseExists = host.IsSome && (readManifestBase root root false [ relative ]).ContainsKey relative
        match AnalyzerHostBaseline.rewrite (Path.Combine(root, relative)) baseExists findings with
        | Ok() -> 0
        | Error errors ->
            for error in errors do Console.Error.WriteLine error
            1

    let summary root guard =
        match guard with
        | "trust-guard" | "platform-guard" | "secret-log-guard" ->
            let count = ensureFiles root guard |> List.filter (fun file -> file.Kind = "cs") |> List.length
            sprintf "%d C# files" count
        | "dependency-guard" -> "source half: C#, XML and lock files"
        | _ -> ""
