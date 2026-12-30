namespace Ghcp.Harness

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.IO
open System.Reflection.Metadata
open System.Reflection.PortableExecutable
open System.Text.Json
open System.Xml.Linq

type ProjectQuery =
    { FullPath: string
      RelativePath: string
      Configuration: string
      Rid: string
      Properties: Map<string, string>
      CompileFiles: (string * string * bool) list
      ProjectReferences: string list
      References: (string * string option * string * string option) list
      ReferenceIdentities: Map<string, string>
      Analyzers: string list
      AdditionalFiles: string list
      EditorConfigFiles: string list
      Snapshots: Map<string, string> }

type ProjectNode =
    { FullPath: string
      RelativePath: string
      DirectoryRelative: string }

type HostFilePlan =
    { FullPath: string
      RelativePath: string
      Area: string
      Kind: string
      Owner: string option
      IsPlatformFile: bool }

type HostFSharpProject =
    { RelativePath: string
      FullPath: string
      CompileFiles: string list
      SdkGeneratedFiles: string list
      References: string list
      Defines: string list
      OtherOptions: string list }

type MsBuildItem =
    { Identity: string
      FullPath: string option
      DefiningProjectFullPath: string option
      ReferenceOutputAssembly: string option }

type MsBuildEvaluation =
    { Properties: Map<string, ParsedText>
      Items: Map<string, MsBuildItem list>
      AssetsPath: string }

module AnalyzerHostSupport =

    [<Literal>]
    let AnalyzersProject = ".harness/analyzers/Ghcp.HarnessAnalyzers.fsproj"

    [<Literal>]
    let HarnessProject = ".harness/Ghcp.Harness.fsproj"

    let tier1Matrix =
        [ for configuration in [ "Debug"; "Release" ] do
              for rid in [ "win-x64"; "linux-x64"; "osx-arm64" ] do
                  configuration, rid ]

    let pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then
            StringComparer.OrdinalIgnoreCase
        else
            StringComparer.Ordinal

    let samePath (left: string) (right: string) =
        pathComparer.Equals(Path.GetFullPath left, Path.GetFullPath right)

    /// FullPath metadata has already been interpreted according to MSBuild's path rules.
    let normalizeMsBuildPath (baseDir: string) (value: string) =
        Path.GetFullPath(value, Path.GetFullPath baseDir)

    let relativePath (root: string) (fullPath: string) =
        PathText.relative (RepoPath.wrap root) (RepoPath.wrap (Path.GetFullPath fullPath))

    let segments (relativePath: string) = PathText.segments (RepoPath.wrap relativePath)

    let firstSegment (relativePath: string) =
        match segments relativePath with
        | head :: _ -> head
        | [] -> ""

    let isPlatformFile (relativePath: string) =
        match segments relativePath with
        | area :: _project :: third :: _ ->
            Set.contains area (set [ "src"; "tools"; "tests"; "bench" ]) && pathComparer.Equals(third, "Platform")
        | _ -> false

    let private isUnderSegments (prefix: string list) (path: string list) =
        let rec under left right =
            match left, right with
            | [], _ -> true
            | x :: xs, y :: ys when pathComparer.Equals(x, y) -> under xs ys
            | _ -> false
        under prefix path

    let isScrapeGuard guard = guard = "scrape-guard" || guard = "scrape-guard-baseline"

    let private restored = ConcurrentDictionary<string, Lazy<Result<unit, string>>>(pathComparer)
    let private restoredRepositories = ConcurrentDictionary<string, Lazy<HostFinding list>>(pathComparer)
    let private solutionProjects = ConcurrentDictionary<string, Lazy<HashSet<string>>>(pathComparer)
    let private queries = ConcurrentDictionary<string, Lazy<Result<ProjectQuery * Set<string>, string>>>(pathComparer)
    let private neutralRidInputs = ConcurrentDictionary<string, Lazy<Result<ProjectQuery, string>>>(pathComparer)
    let private neutralGraphInputs = ConcurrentDictionary<string, Lazy<Result<Map<string, string> list list, string>>>(pathComparer)
    let private securityInputs = ConcurrentDictionary<string, Lazy<Result<MsBuildEvaluation, string>>>(pathComparer)
    let private fsharpQueries = ConcurrentDictionary<string, Lazy<Result<HostFSharpProject, string>>>(pathComparer)
    let private sdkInputs = ConcurrentDictionary<string, Lazy<Result<string * string * string * string, string>>>(pathComparer)
    let private projectNodes = ConcurrentDictionary<string, Lazy<ProjectNode list>>(pathComparer)
    let private generatedInputGates = ConcurrentDictionary<string, obj>(pathComparer)
    let private stableRoot = lazy (Repo.tryFindRoot () |> Option.map Path.TrimEndingDirectorySeparator)

    let private cached (cache: ConcurrentDictionary<string, Lazy<'T>>) key compute =
        cache.GetOrAdd(key, fun _ -> lazy (compute ())).Value

    let private key root path parts = String.Join("\u0000", root :: path :: parts)

    let private isStableRoot root = stableRoot.Value |> Option.exists (fun stable -> pathComparer.Equals(stable, root))

    // Different cells can write the same SDK-generated files, including while another cell snapshots them.
    let private withGeneratedInputs fullPath query =
        lock (generatedInputGates.GetOrAdd(fullPath, fun _ -> obj())) query

    let parallelMap work inputs =
        inputs
        |> List.map (fun input -> async { return work input })
        |> fun jobs -> Async.Parallel(jobs, maxDegreeOfParallelism = min 4 Environment.ProcessorCount)
        |> Async.RunSynchronously
        |> Array.toList

    let setRestoreConfigFile (path: string option) =
        DotNet.setRestoreConfigFile (Option.map Path.GetFullPath path)
        restored.Clear()
        restoredRepositories.Clear()
        solutionProjects.Clear()
        queries.Clear()
        neutralRidInputs.Clear()
        neutralGraphInputs.Clear()
        securityInputs.Clear()
        fsharpQueries.Clear()
        sdkInputs.Clear()
        projectNodes.Clear()

    let finding rule path message : HostFinding = { Rule = rule; Path = path; Line = 0; Message = message }

    let private hasHarness root = File.Exists(Path.Combine(root, AnalyzersProject)) && File.Exists(Path.Combine(root, HarnessProject))

    let private inRestoreBatch root fullPath =
        hasHarness root
        && (cached solutionProjects root (fun () ->
                let document = XDocument.Load(Path.Combine(root, Repo.SolutionFileName))
                let projects = HashSet<string>(pathComparer)
                for project in document.Descendants(XName.Get "Project") do
                    projects.Add(normalizeMsBuildPath root (project.Attribute(XName.Get "Path").Value)) |> ignore
                for project in [ AnalyzersProject; HarnessProject ] do
                    projects.Add(normalizeMsBuildPath root project) |> ignore
                projects)).Contains fullPath

    let private restoreRepo root =
        cached restoredRepositories root (fun () ->
            [ for relative, result in DotNet.restoreAnalyzerInputs root do
                  if result.ExitCode <> 0 then
                      yield finding "SCAN.restore" relative (sprintf "exit %d: %s" result.ExitCode (Output.combined result.Stdout result.Stderr)) ])

    let private usesSharedRestore root fullPath = File.Exists fullPath && inRestoreBatch root fullPath

    let internal canBatchSecurityQueries root projects =
        isStableRoot root
        && List.forall (normalizeMsBuildPath root >> usesSharedRestore root) projects

    let ensureRestored (root: string) (relativePath: string) : Result<unit, string> =
        let fullPath = normalizeMsBuildPath root relativePath
        if usesSharedRestore root fullPath then
            match restoreRepo root with
            | [] -> Ok()
            | errors -> Error(String.Join("; ", errors |> List.map (fun error -> error.Path + ": " + error.Message)))
        else
            cached restored (key root fullPath []) (fun () ->
                let result = DotNet.restoreProject root fullPath
                if result.ExitCode = 0 then Ok()
                else Error(sprintf "SCAN.restore %s exit %d: %s" relativePath result.ExitCode (Output.combined result.Stdout result.Stderr)))

    let ensureHarnessRestored root = restoreRepo root

    let prepareFixtureRestore root matrix projects =
        match DotNet.restoreFixtureInputs root matrix with
        | None -> ()
        | Some result ->
            let outcome =
                if result.ExitCode = 0 then Ok()
                else Error(sprintf "SCAN.restore exit %d: %s" result.ExitCode (Output.combined result.Stdout result.Stderr))
            for project in projects do
                let fullPath = normalizeMsBuildPath root project
                restored.TryAdd(key root fullPath [], lazy outcome) |> ignore

    let private msbuildWithSwitches
        (root: string) (project: string) (globals: (string * string) list) (targets: string list)
        (properties: string list) (items: string list) switches (read: JsonElement -> 'T) : Result<'T, string> =
        let fullPath = normalizeMsBuildPath root project
        let result =
            Proc.runCaptureBounded (32 * 1024 * 1024) root DotNet.environment (Some(TimeSpan.FromMinutes 5.0)) "dotnet"
                [ yield "msbuild"
                  yield fullPath
                  yield "-nologo"
                  yield "-nr:false"
                  yield! switches
                  for name, value in globals do yield "-p:" + name + "=" + value
                  if not targets.IsEmpty then yield "-t:" + String.Join(";", targets)
                  if not properties.IsEmpty then yield "-getProperty:" + String.Join(",", properties)
                  // A lone property query otherwise prints plain text rather than JSON.
                  if items.IsEmpty && properties.Length = 1 then yield "-getItem:ProjectReference"
                  elif not items.IsEmpty then yield "-getItem:" + String.Join(",", items) ]
        if result.ExitCode <> 0 || result.Truncated then
            Error(sprintf "MSBuild query for %s (%A) exited %d: %s" project globals result.ExitCode (Output.combined result.Stdout result.Stderr))
        else
            try
                use document = JsonDocument.Parse result.Stdout
                Ok(read document.RootElement)
            with ex -> Error(sprintf "MSBuild JSON for %s (%A): %s" project globals ex.Message)

    let private msbuild root project globals targets properties items read =
        msbuildWithSwitches root project globals targets properties items [] read

    let private property (document: JsonElement) name =
        let value = document.GetProperty("Properties").GetProperty(name: string)
        if value.ValueKind <> JsonValueKind.String then failwithf "property %s must be a string" name
        value

    let private items (document: JsonElement) name =
        document.GetProperty("Items").GetProperty(name: string).EnumerateArray()

    let private requiredString (item: JsonElement) name =
        match HostJson.stringProperty name item with
        | Some value when not (String.IsNullOrWhiteSpace value) -> value
        | _ -> failwithf "MSBuild item is missing %s metadata" name

    let private itemPath directory item name = requiredString item name |> normalizeMsBuildPath directory

    let private optionalPath directory name item =
        HostJson.stringProperty name item
        |> Option.filter (String.IsNullOrWhiteSpace >> not)
        |> Option.map (normalizeMsBuildPath directory)

    let private validateAssets directory document =
        let value = (property document "ProjectAssetsFile").GetString()
        if String.IsNullOrWhiteSpace value || not (File.Exists(normalizeMsBuildPath directory value)) then
            failwithf "restored ProjectAssetsFile is missing: %s" value

    let private evaluate restore root projectRelative globals properties itemNames =
        let directory = Path.GetDirectoryName(normalizeMsBuildPath root projectRelative)
        let requested =
            if restore && not (List.contains "ProjectAssetsFile" properties) then "ProjectAssetsFile" :: properties
            else properties
        let ready = if restore then ensureRestored root projectRelative else Ok()
        ready
        |> Result.bind (fun () ->
            msbuild root projectRelative globals [] requested itemNames (fun document ->
                if restore then validateAssets directory document
                { Properties =
                    [ for name in properties -> name, ParsedText.ofJsonString(property document name) ] |> Map.ofList
                  Items =
                    [ for name in itemNames do
                          let entries =
                              [ for item in items document name ->
                                    { Identity = requiredString item "Identity"
                                      FullPath = optionalPath directory "FullPath" item
                                      DefiningProjectFullPath = optionalPath directory "DefiningProjectFullPath" item
                                      ReferenceOutputAssembly = HostJson.stringProperty "ReferenceOutputAssembly" item } ]
                          yield name, entries ]
                    |> Map.ofList
                  AssetsPath =
                    if requested |> List.contains "ProjectAssetsFile" then (property document "ProjectAssetsFile").GetString()
                    else "" }))

    let evaluateMsBuild root projectRelative globals properties itemNames =
        evaluate true root projectRelative globals properties itemNames

    let evaluateMsBuildWithoutRestore root projectRelative globals properties itemNames =
        evaluate false root projectRelative globals properties itemNames

    let evaluateSecurityInputs root project configuration rid =
        let root = Path.GetFullPath root |> Path.TrimEndingDirectorySeparator
        let full = normalizeMsBuildPath root project
        let snapshot () =
            // Security consumes evaluation inputs, not values that a target may overwrite.
            // Standalone egress also needs this snapshot for projects without a lockfile.
            evaluate false root full [ "Configuration", configuration; "RuntimeIdentifier", rid ]
                [ "NoWarn"; "WarningsNotAsErrors"; "SuppressTrimAnalysisWarnings"; "IlcTreatWarningsAsErrors"
                  "PublishTrimmed"; "_TrimmerShowRedundantSuppressions"; "ProjectAssetsFile"; "TargetFramework" ]
                [ "PackageReference"; "ProjectReference"; "Compile" ]
        // Only the gate's checkout is stable across consumers; fixtures may change in place.
        if isStableRoot root then cached securityInputs (key root full [ configuration; rid ]) snapshot
        else snapshot ()

    let evaluateRestoredSecurityInputs root project configuration rid =
        ensureRestored root project
        |> Result.bind (fun () -> evaluateSecurityInputs root project configuration rid)
        |> Result.bind (fun result ->
            // Asset existence is checked on the evaluated path (which may be cell-specific).
            let full = normalizeMsBuildPath root project
            let assets = result.AssetsPath
            if String.IsNullOrWhiteSpace assets || not (File.Exists(normalizeMsBuildPath (Path.GetDirectoryName full) assets)) then
                Error(sprintf "restored ProjectAssetsFile is missing: %s" assets)
            else Ok result)

    let evaluatedBannedSuppressions root project configuration rid =
        evaluateRestoredSecurityInputs root project configuration rid
        |> Result.map (fun inputs ->
            [ for name in [ "NoWarn"; "WarningsNotAsErrors" ] do
                  if MsBuildList.items inputs.Properties.[name] |> List.exists (fun id -> String.Equals(id, "RS0030", StringComparison.OrdinalIgnoreCase)) then
                      yield finding "BANNED.suppression" project (sprintf "evaluated %s contains RS0030 (%s/%s)" name configuration rid) ])

    let private queryProperties =
        [ "DefineConstants"; "LangVersion"; "MaxSupportedLangVersion"; "Features"; "InterceptorsNamespaces"; "InterceptorsPreviewNamespaces"
          "Nullable"; "AllowUnsafeBlocks"; "CheckForOverflowUnderflow"; "TreatWarningsAsErrors"; "WarningsAsErrors"; "WarningsNotAsErrors"; "NoWarn"
          "RunAnalyzers"; "RunAnalyzersDuringBuild"; "_SkipAnalyzers"; "CodeAnalysisRuleSet"; "ResolvedCodeAnalysisRuleSet"
          "MSBuildAllProjects"; "WarningLevel"; "AnalysisLevel"; "AssemblySearchPaths"; "RuntimeIdentifier"; "TargetFramework"
          "GhcpCompilerIntermediateDirectory"; "GhcpCompilerGeneratedDirectory"; "GhcpScanUsedPortableAssets"
          "RoslynTargetsPath"; "NETCoreSdkVersion"; "ProjectAssetsFile"; "AssemblyName"; "OutputType" ]

    let private queryItems =
        [ "Compile"; "IntermediateAssembly"; "ReferencePath"; "ReferencePathWithRefAssemblies"; "_ResolvedProjectReferencePaths"; "ProjectReference"; "Analyzer"; "AdditionalFiles"; "EditorConfigFiles" ]

    // BeforeCompile collects imported package inputs (including MTP's test entry point).
    // CoreCompile with SkipCompilerExecution runs the same final input/config targets as a build, not csc.
    let private compilationTargets =
        [ "ResolveReferences"; "FindReferenceAssembliesForReferences"; "GenerateAssemblyInfo"; "GenerateGlobalUsings"
          "GenerateMSBuildEditorConfigFile"; "BeforeCompile"; "ResolveCodeAnalysisRuleSet"; "CoreCompile" ]

    let private compilationGlobals configuration rid =
        [ "BuildProjectReferences", "false"; "SkipCompilerExecution", "true"; "GhcpScanCompilerInputs", "true"
          "ResolveAssemblyReferencesSilent", "false"
          "Configuration", configuration; "RuntimeIdentifier", rid ]

    let private readInputs (root: string) (directory: string) (document: JsonElement) =
        validateAssets directory document
        let properties = [ for name in queryProperties -> name, (property document name).GetString() ] |> Map.ofList
        // On Unix the raw IntermediateOutputPath can contain MSBuild's Windows separators.
        // The evaluated item's FullPath uses the same path rules as Compile.FullPath.
        let mutable assembly = items document "IntermediateAssembly"
        if not (assembly.MoveNext()) then failwith "no evaluated IntermediateAssembly item"
        let intermediate = Path.GetDirectoryName(itemPath directory assembly.Current "FullPath")
        if assembly.MoveNext() then failwith "multiple evaluated IntermediateAssembly items"
        let compile =
            [ for item in items document "Compile" do
                  let full = itemPath directory item "FullPath"
                  let generated = PathText.isUnder (RepoPath.wrap intermediate) (RepoPath.wrap full)
                  yield full, relativePath root full, generated ]
        properties, compile, intermediate

    let private captureGeneratedInputs intermediate generated compile additional configs =
        let under root path = PathText.isUnder (RepoPath.wrap root) (RepoPath.wrap path)
        let distinctGeneratorRoot = not (pathComparer.Equals(intermediate, generated))
        let inGeneratedRoot path = distinctGeneratorRoot && under generated path
        let isGenerated path = under intermediate path || inGeneratedRoot path
        [ for full, _, inIntermediate in compile do
              if inIntermediate || inGeneratedRoot full then yield full
          for path in additional do
              if isGenerated path then yield path
          for path in configs do
              if isGenerated path || pathComparer.Equals(Path.GetFileName path, "Ghcp.BannedApi.editorconfig") then yield path ]
        |> List.distinct
        |> List.map (fun path -> path, File.ReadAllText path)
        |> Map.ofList

    let private referenceIdentity path =
        use stream = File.OpenRead path
        use pe = new PEReader(stream)
        let reader = pe.GetMetadataReader()
        let mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid)
        // Read CLI metadata, not the entire reference PE. The child checks the same stamp.
        sprintf "%O/%d/%d" mvid stream.Length (File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks)

    let private parseMsBuildJson root fullPath configuration rid (document: JsonElement) =
        let directory = Path.GetDirectoryName(fullPath: string)
        let properties, compile, intermediate = readInputs root directory document
        let generated =
            match properties.["GhcpCompilerGeneratedDirectory"] with
            | "" -> intermediate
            | path -> normalizeMsBuildPath directory path |> Path.TrimEndingDirectorySeparator
        let resolved =
            [ for item in items document "ReferencePathWithRefAssemblies" do
                  yield itemPath directory item "FullPath",
                        optionalPath directory "MSBuildSourceProjectFile" item,
                        HostJson.stringOr "ReferenceSourceTarget" "" item,
                        HostJson.stringProperty "Aliases" item ]
        let projectReferences = HashSet<string>(pathComparer)
        for _, project, kind, _ in resolved do
            if kind = "ProjectReference" then project |> Option.iter (fun path -> projectReferences.Add path |> ignore)
        // ResolveAssemblyReference can omit an unbuilt project DLL. GetTargetPath still gives the
        // owning project, so references remain in memory on a clean checkout as well as after a build.
        let unbuilt =
            [ for item in items document "_ResolvedProjectReferencePaths" do
                  let project = itemPath directory item "MSBuildSourceProjectFile"
                  if projectReferences.Add project then
                      yield itemPath directory item "FullPath", Some project, "ProjectReference", HostJson.stringProperty "Aliases" item ]
        let paths name = [ for item in items document name -> itemPath directory item "FullPath" ]
        let additional = paths "AdditionalFiles"
        let configs = paths "EditorConfigFiles"
        let resolvedPaths = paths "ReferencePath" @ [ for path, _, _, _ in resolved -> path ] |> List.distinct
        let identities =
            resolved
            |> List.choose (fun (path, _, kind, _) -> if kind = "ProjectReference" then None else Some path)
            |> List.distinct
            |> List.map (fun path -> path, referenceIdentity path)
            |> Map.ofList
        { FullPath = fullPath
          RelativePath = relativePath root fullPath
          Configuration = configuration
          Rid = rid
          Properties =
            properties
            |> Map.add "GhcpResolvedReferencePaths" (JsonSerializer.Serialize resolvedPaths)
            |> Map.add "GhcpCompilerOutputDirectory" intermediate
          CompileFiles = compile
          ProjectReferences = paths "ProjectReference"
          References = resolved @ unbuilt
          ReferenceIdentities = identities
          Analyzers = paths "Analyzer"
          AdditionalFiles = additional
          EditorConfigFiles = configs
          Snapshots = captureGeneratedInputs intermediate generated compile additional configs }

    let private restoredRuntimeIdentifiers directory (properties: Map<string, string>) =
        let path = normalizeMsBuildPath directory properties.["ProjectAssetsFile"]
        let framework = properties.["TargetFramework"]
        use stream = File.OpenRead path
        use assets = JsonDocument.Parse stream
        let targets = assets.RootElement.GetProperty("targets")
        if not (targets.TryGetProperty framework |> fst) then
            failwithf "restored assets have no %s target" framework
        [ for rid in MsBuild.securityRids do
              if targets.TryGetProperty(framework + "/" + rid) |> fst then yield rid ]
        |> Set.ofList

    let private queryProjectWithRid root configuration rid fullPath =
        cached queries (key root fullPath [ configuration; rid ]) (fun () ->
            msbuildWithSwitches root fullPath (compilationGlobals configuration rid) compilationTargets queryProperties queryItems
                [ "-warnAsError:MSB3245,MSB3246,MSB3277" ] (fun document ->
                    let query = parseMsBuildJson root fullPath configuration rid document
                    let identifiers =
                        if rid = "" then restoredRuntimeIdentifiers (Path.GetDirectoryName fullPath) query.Properties
                        else Set.empty
                    query, identifiers))

    let private queryRidNeutralProject root configuration rid fullPath (neutral: ProjectQuery) =
        cached neutralRidInputs (key root fullPath [ configuration; rid ]) (fun () ->
            let directory = Path.GetDirectoryName(fullPath: string)
            let graphItems =
                [ "ProjectReference"; "PackageReference"; "FrameworkReference"; "PackageVersion"; "GlobalPackageReference"; "PackageDownload" ]
            let snapshotItems = List.map (fun name -> "_GhcpRestore" + name) graphItems
            let incidentalMetadata =
                set [ "CreatedTime"; "ModifiedTime"; "AccessedTime"; "DefiningProjectFullPath"; "DefiningProjectDirectory"
                      "DefiningProjectName"; "DefiningProjectExtension" ]
            let graph names (document: JsonElement) =
                [ for name in names ->
                      [ for item in items document name ->
                            // Snapshot copies have different provenance; neither that nor timestamps affect restore.
                            [ for metadata in item.EnumerateObject() do
                                  if not (incidentalMetadata.Contains metadata.Name) then
                                      yield metadata.Name, metadata.Value.GetString() ]
                            |> Map.ofList ] ]
            let baseline =
                cached neutralGraphInputs (key root fullPath [ configuration ]) (fun () ->
                    msbuild root fullPath (compilationGlobals configuration "") [] [] graphItems (graph graphItems))
            baseline
            |> Result.bind (fun expected ->
                let globals = ("GhcpScanRidNeutralAssets", "true") :: compilationGlobals configuration rid
                msbuildWithSwitches root fullPath globals ("GhcpCaptureRidNeutralInputs" :: compilationTargets) queryProperties
                    (queryItems @ snapshotItems) [ "-warnAsError:MSB3245,MSB3246,MSB3277" ] (fun document ->
                        let propertyValue name = (property document name).GetString()
                        if propertyValue "GhcpScanUsedPortableAssets" <> "true" || propertyValue "RuntimeIdentifier" <> rid then
                            failwith "RID-neutral asset selection did not restore the requested RID before reference resolution"
                        if graph snapshotItems document <> expected
                           || propertyValue "TargetFramework" <> neutral.Properties.["TargetFramework"]
                           || not (samePath (normalizeMsBuildPath directory (propertyValue "ProjectAssetsFile"))
                                        (normalizeMsBuildPath directory neutral.Properties.["ProjectAssetsFile"])) then
                            failwith "RID changes restore inputs but this project has no restored RID target"
                        parseMsBuildJson root fullPath configuration rid document)))

    let queryRestoredProject root configuration rid fullPath =
        let fullPath = normalizeMsBuildPath root fullPath
        withGeneratedInputs fullPath (fun () ->
            let neutral = queryProjectWithRid root configuration "" fullPath
            if rid = "" then Result.map fst neutral
            else
                neutral |> Result.bind (fun (query, identifiers) ->
                    if identifiers.Contains rid then queryProjectWithRid root configuration rid fullPath |> Result.map fst
                    else queryRidNeutralProject root configuration rid fullPath query))

    let queryProject root configuration rid fullPath =
        ensureRestored root (relativePath root fullPath)
        |> Result.bind (fun () -> queryRestoredProject root configuration rid fullPath)

    let queryFSharpProject root relative configuration extraGlobals =
        let fullPath = normalizeMsBuildPath root relative
        let key = key root fullPath (configuration :: [ for name, value in extraGlobals do yield name; yield value ])
        cached fsharpQueries key (fun () ->
            let directory = Path.GetDirectoryName fullPath
            ensureRestored root relative
            |> Result.bind (fun () ->
                withGeneratedInputs fullPath (fun () ->
                    msbuild root relative ([ "Configuration", configuration; "RuntimeIdentifier", ""; "BuildProjectReferences", "false" ] @ extraGlobals)
                        [ "ResolveAssemblyReferences"; "BeforeCompile"; "FSharpSourceCodeCompileOrder" ]
                        [ "ProjectAssetsFile"; "DefineConstants"; "LangVersion"; "OtherFlags"; "TargetFrameworkMonikerAssemblyAttributesPath" ]
                        [ "Compile"; "ReferencePath"; "_FsGeneratedTfmAttributesSource"; "FsGeneratedSource" ]
                        (fun document ->
                            validateAssets directory document
                            let paths name = [ for item in items document name -> itemPath directory item "FullPath" ]
                            let read name = (property document name).GetString()
                            if not (String.IsNullOrWhiteSpace(read "OtherFlags")) then
                                failwith "F# OtherFlags are not audited; use evaluated MSBuild compiler inputs"
                            let frameworkAttributes = paths "_FsGeneratedTfmAttributesSource"
                            match frameworkAttributes with
                            | [] -> ()
                            | [ source ] when samePath source (normalizeMsBuildPath directory (read "TargetFrameworkMonikerAssemblyAttributesPath")) -> ()
                            | _ -> failwith "unexpected SDK-generated F# target framework attribute input"
                            let assemblyInfoName = Path.GetFileNameWithoutExtension(fullPath) + ".AssemblyInfo.fs"
                            let assemblyInfo = paths "FsGeneratedSource" |> List.filter (fun source -> Path.GetFileName source = assemblyInfoName)
                            let version = (property document "LangVersion").GetString()
                            { RelativePath = relative
                              FullPath = fullPath
                              CompileFiles = paths "Compile"
                              SdkGeneratedFiles = frameworkAttributes @ assemblyInfo
                              References = paths "ReferencePath"
                              Defines = MsBuildList.items (ParsedText.ofJsonString(property document "DefineConstants"))
                              OtherOptions = [ if version.Length > 0 then yield "--langversion:" + version ] }))))

    let analyzerSdk root =
        cached sdkInputs root (fun () ->
            ensureRestored root AnalyzersProject
            |> Result.bind (fun () ->
                msbuild root AnalyzersProject [] [] [ "RoslynTargetsPath"; "NETCoreSdkVersion"; "ProjectAssetsFile"; "TargetFramework" ] []
                    (fun document ->
                        let read name = (property document name).GetString()
                        validateAssets (Path.GetDirectoryName(normalizeMsBuildPath root AnalyzersProject)) document
                        read "RoslynTargetsPath", read "NETCoreSdkVersion", read "ProjectAssetsFile", read "TargetFramework")))

    let dotnetSdk root =
        msbuild root HarnessProject [] [] [ "MSBuildSDKsPath"; "NETCoreSdkVersion" ] [] (fun document ->
            let sdks = (property document "MSBuildSDKsPath").GetString() |> Path.TrimEndingDirectorySeparator
            let version = (property document "NETCoreSdkVersion").GetString()
            version, Path.GetDirectoryName sdks)

    /// The evaluated project set of one tree. A fixture family asks for it once per tree, so the
    /// repository walk is cached for the invocation instead of repeated per plan.
    let loadProjectNodes root =
        cached projectNodes (Path.GetFullPath root) (fun () ->
            Repo.enumerateSourceFiles root [] [ ".csproj" ]
            |> List.map (fun relative ->
                let full = normalizeMsBuildPath root relative
                { FullPath = full; RelativePath = relative; DirectoryRelative = relativePath root (Path.GetDirectoryName full) }))

    let private kindOf (relative: string) =
        let extension = Path.GetExtension relative
        let hasExtension candidate = String.Equals(extension, candidate, StringComparison.OrdinalIgnoreCase)
        let hasName candidate = String.Equals(Path.GetFileName relative, candidate, StringComparison.OrdinalIgnoreCase)
        if hasExtension ".cs" then Some "cs"
        elif hasExtension ".fs" then Some "fs"
        elif hasExtension ".fsx" then Some "fsx"
        elif hasName "packages.lock.json" then Some "lock"
        elif List.exists hasExtension [ ".csproj"; ".fsproj"; ".vbproj"; ".vcxproj"; ".proj"; ".props"; ".targets" ] then Some "xml"
        elif hasExtension ".globalconfig" || hasName ".editorconfig" then Some "editorconfig"
        else None

    let private sourceAreas = [ "src"; "tools"; "tests"; "bench" ]

    let includeForGuard guard relative kind =
        match guard with
        | "trust-guard" -> kind = "cs" && List.contains (firstSegment relative) [ "src"; "tools"; "tests" ]
        | "platform-guard" | "secret-log-guard" -> kind = "cs" && List.contains (firstSegment relative) sourceAreas
        | "dependency-guard" -> kind = "cs" || kind = "xml" || kind = "lock"
        | "banned" | "banned-api" -> kind = "cs" || kind = "xml" || kind = "editorconfig"
        | guard when isScrapeGuard guard -> kind = "fs" || kind = "fsx"
        | "scan-host" -> kind = "cs" && isUnderSegments [ "src"; "Ghcp" ] (segments relative)
        | _ -> false

    let buildFilePlans root scanRoot fixtureMode (nodes: ProjectNode list) guard =
        let relatives =
            if fixtureMode then Repo.treeFiles scanRoot
            elif isScrapeGuard guard then
                Repo.committableFiles root
                |> List.filter (fun relative ->
                    not (isUnderSegments [ ".harness"; "fixtures" ] (segments relative))
                    && File.Exists(normalizeMsBuildPath root relative))
            else Repo.enumerateSourceFiles root [] [ ".cs"; ".csproj"; ".fsproj"; ".vbproj"; ".vcxproj"; ".proj"; ".props"; ".targets"; "packages.lock.json"; ".editorconfig"; ".globalconfig" ]
        [ for relative in relatives do
              match kindOf relative with
              | Some kind when includeForGuard guard relative kind ->
                  let owner =
                      if kind <> "cs" then None
                      else
                          let parts = segments relative
                          nodes
                          |> List.choose (fun node ->
                              let directory = segments node.DirectoryRelative
                              if isUnderSegments directory parts then Some(directory.Length, node.RelativePath) else None)
                          |> List.sortByDescending fst
                          |> List.tryHead
                          |> Option.map snd
                  yield { FullPath = normalizeMsBuildPath scanRoot relative; RelativePath = relative
                          Area = firstSegment relative; Kind = kind; Owner = owner; IsPlatformFile = isPlatformFile relative }
              | _ -> () ]

    let ensureFiles root guard = buildFilePlans root root false [] guard
