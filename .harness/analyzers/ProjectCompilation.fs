namespace Ghcp.Harness

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Collections.Immutable
open System.IO
open System.Reflection
open System.Reflection.Metadata
open System.Reflection.PortableExecutable
open System.Runtime.Loader
open System.Text
open System.Text.Json
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.Diagnostics
open Microsoft.CodeAnalysis.Text

type ProjectPlan =
    { RelativePath: string
      FullPath: string
      Configuration: string
      Rid: string
      Properties: Map<string, JsonElement>
      CompileFiles: (string * string * bool) list
      References: (string * string option * string * ImmutableArray<string> * string option) list
      Analyzers: string list
      AdditionalFiles: string list
      EditorConfigFiles: string list
      Snapshots: Map<string, string> }

type FilePlan =
    { FullPath: string
      RelativePath: string
      Area: string
      Kind: string
      Owner: string option
      IsPlatformFile: bool }

type FSharpProjectPlan =
    { RelativePath: string
      FullPath: string
      CompileFiles: string list
      References: string list
      Defines: string list
      OtherOptions: string list }

type ScanPlan =
    { RepoRoot: string
      ScanRoot: string
      Guard: string
      FixtureMode: bool
      Projects: ProjectPlan list
      Files: FilePlan list
      BannedBaseLines: Map<string, string>
      ScrapeBase: Map<string, string>
      FSharpProjects: FSharpProjectPlan list
      LoaderPath: string
      LoaderReferences: string list
      SelfTestCases: string list }

    /// Goal 0007b's primitive plan is valid only against a registry it was reviewed against: the registry the plan
    /// landed on main with, and the one this precursor applies its first four bindings in. Any other registry
    /// disables the exemption.
    static member private Goal0007bRegistries =
        set [ "d56a37a8452c5410345558f30ed8b895f450e7ecf9ac4b9acf1e138fe1dcba4e"
              "f815514d818a4fbe438e8ca399da2e4f78bd269b64b401bdeccaa3c4252c4e65" ]

    member this.Goal0007bPrimitives =
        let digestOf (text: string) =
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes text)
            |> Convert.ToHexStringLower
        match this.ScrapeBase.TryFind "parser-primitives.json" with
        | Some text -> ScanPlan.Goal0007bRegistries.Contains(digestOf text)
        | None -> false

type FixtureOverride =
    { ProjectRelativePath: string
      FullPath: string
      RelativePath: string
      Text: string }

type ScanSource =
    { File: FilePlan
      Tree: SyntaxTree
      Compilation: CSharpCompilation
      SemanticModel: SemanticModel }

[<Struct>]
type CompilerMetrics =
    { Compile: int
      Analyzers: int
      Generators: int
      GeneratedTrees: int
      GeneratorDiagnostics: int }

type CompilationSet =
    { Projects: (ProjectPlan * CSharpCompilation * ImmutableArray<Diagnostic>) list
      Sources: ScanSource list
      AdditionalFiles: Dictionary<CSharpCompilation, ImmutableArray<AdditionalText>>
      Metrics: Dictionary<CSharpCompilation, CompilerMetrics>
      Findings: RuleFinding list }

module ProjectCompilation =

    let pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
        else StringComparer.Ordinal

    let private propertyString name (project: ProjectPlan) =
        project.Properties.[name].GetString()

    let roslynBehindFindings projects =
        let latest = LanguageVersionFacts.MapSpecifiedToEffectiveVersion LanguageVersion.Latest
        let latestText = LanguageVersionFacts.ToDisplayString latest
        let hasLatest, latestVersion = Version.TryParse latestText
        [ for project: ProjectPlan in projects do
              let maximum = project.Properties.TryFind "MaxSupportedLangVersion" |> Option.bind (fun value ->
                  if value.ValueKind = JsonValueKind.String then Some(value.GetString()) else None)
              let report rule message = { Rule = rule; Path = project.RelativePath; Line = 0; Message = message }
              match maximum |> Option.map (fun value -> Version.TryParse(value: string)) with
              | Some(true, limit) when hasLatest ->
                  if RoslynSupport.behind latestVersion limit then
                      yield report "SCAN.roslyn-behind" (sprintf "Roslyn latest is C# %s but the project supports %O" latestText limit)
              | _ -> yield report "SCAN.host" (sprintf "missing or invalid C# language version; Roslyn latest %s, MSBuild maximum %A" latestText maximum) ]

    let private propertyText name (project: ProjectPlan) =
        project.Properties.TryFind name |> Option.map ParsedText.ofJsonString

    let private propertyItems name project =
        match propertyText name project with
        | Some text -> MsBuildList.items text
        | None -> []

    let private propertyBool name project =
        String.Equals(propertyString name project, "true", StringComparison.OrdinalIgnoreCase)

    let parseOptions (project: ProjectPlan) =
        let requested = propertyString "LangVersion" project
        let mutable version = LanguageVersion.Default
        if requested.Length > 0 && not (LanguageVersionFacts.TryParse(requested, &version)) then
            failwithf "invalid MSBuild LangVersion: %s" requested
        let features = propertyString "Features" project
        let interceptors =
            [ propertyString "InterceptorsNamespaces" project; propertyString "InterceptorsPreviewNamespaces" project ]
            |> List.filter (String.IsNullOrEmpty >> not)
            |> String.concat ";"
        let switches = [ if features.Length > 0 then yield "/features:" + features ]
        let parsed = CSharpCommandLineParser.Default.Parse(switches, Path.GetDirectoryName project.FullPath, null, null)
        let enabled = Dictionary<string, string>(parsed.ParseOptions.Features, StringComparer.Ordinal)
        if interceptors.Length > 0 then enabled.["InterceptorsNamespaces"] <- interceptors
        CSharpParseOptions(version)
            .WithPreprocessorSymbols(propertyItems "DefineConstants" project)
            .WithDocumentationMode(DocumentationMode.Parse)
            .WithFeatures(enabled)

    let diagnosticsConfiguration (project: ProjectPlan) =
        propertyBool "TreatWarningsAsErrors" project,
        propertyItems "WarningsAsErrors" project,
        propertyItems "NoWarn" project

    let private compileOptions fixture (project: ProjectPlan) =
        let all, warningsAsErrors, noWarn = diagnosticsConfiguration project
        // The SDK translates AnalysisLevel/TFM into WarningLevel before invoking Csc.
        let warningLevel =
            match propertyString "WarningLevel" project with
            | "" -> 4
            | value ->
                match Int32.TryParse value with
                | true, level when level >= 0 -> level
                | _ -> failwithf "invalid MSBuild WarningLevel: %s" value
        let nullable =
            match propertyString "Nullable" project with
            | value when String.Equals(value, "enable", StringComparison.OrdinalIgnoreCase) -> NullableContextOptions.Enable
            | value when String.Equals(value, "warnings", StringComparison.OrdinalIgnoreCase) -> NullableContextOptions.Warnings
            | value when String.Equals(value, "annotations", StringComparison.OrdinalIgnoreCase) -> NullableContextOptions.Annotations
            | value when value = "" || String.Equals(value, "disable", StringComparison.OrdinalIgnoreCase) -> NullableContextOptions.Disable
            | value -> failwithf "invalid MSBuild Nullable: %s" value
        let specific = Dictionary<string, ReportDiagnostic>(StringComparer.OrdinalIgnoreCase)
        let setDiagnostics severity ids =
            for id: string in ids do
                match Int32.TryParse id with
                | true, number -> specific.[sprintf "CS%04d" number] <- severity
                | _ -> specific.[id] <- severity
        setDiagnostics ReportDiagnostic.Error warningsAsErrors
        setDiagnostics ReportDiagnostic.Warn (propertyItems "WarningsNotAsErrors" project)
        setDiagnostics ReportDiagnostic.Suppress noWarn
        let kind =
            if fixture then OutputKind.DynamicallyLinkedLibrary
            else
                match propertyString "OutputType" project with
                | "Exe" -> OutputKind.ConsoleApplication
                | "WinExe" -> OutputKind.WindowsApplication
                | "Module" -> OutputKind.NetModule
                | _ -> OutputKind.DynamicallyLinkedLibrary
        CSharpCompilationOptions(kind,
            warningLevel = warningLevel,
            generalDiagnosticOption = (if all then ReportDiagnostic.Error else ReportDiagnostic.Default),
            specificDiagnosticOptions = specific,
            nullableContextOptions = nullable,
            checkOverflow = propertyBool "CheckForOverflowUnderflow" project,
            allowUnsafe = propertyBool "AllowUnsafeBlocks" project)

    let private referenceAliases (item: JsonElement) =
        match JsonRead.tryProperty "aliases" item with
        | Some value -> ImmutableArray.CreateRange(MsBuildList.items (ParsedText.ofJsonString value))
        | None -> ImmutableArray<string>.Empty

    let private parseProject (element: JsonElement) : ProjectPlan =
        let string name = element.GetProperty(name: string).GetString()
        { RelativePath = string "relativePath"
          FullPath = string "fullPath"
          Configuration = string "configuration"
          Rid = string "rid"
          Properties = JsonRead.objectProperties "properties" element |> Map.ofList
          CompileFiles =
            [ for item in element.GetProperty("compile").EnumerateArray() ->
                  item.GetProperty("fullPath").GetString(), item.GetProperty("relativePath").GetString(), item.GetProperty("generated").GetBoolean() ]
          References =
            [ for item in element.GetProperty("references").EnumerateArray() ->
                  item.GetProperty("path").GetString(), JsonRead.stringProperty "project" item,
                  item.GetProperty("referenceSourceTarget").GetString(), referenceAliases item, JsonRead.stringProperty "identity" item ]
          Analyzers = JsonRead.stringArray "analyzers" element
          AdditionalFiles = JsonRead.stringArray "additionalFiles" element
          EditorConfigFiles = JsonRead.stringArray "editorConfigFiles" element
          Snapshots = JsonRead.objectProperties "snapshots" element |> List.map (fun (path, value) -> path, value.GetString()) |> Map.ofList }

    let private parseFile (element: JsonElement) : FilePlan =
        { FullPath = JsonRead.stringOr "fullPath" "" element
          RelativePath = JsonRead.stringOr "relativePath" "" element
          Area = JsonRead.stringOr "area" "" element
          Kind = JsonRead.stringOr "kind" "" element
          Owner = JsonRead.stringProperty "owner" element
          IsPlatformFile = JsonRead.boolOr "isPlatformFile" false element }

    let parsePlan (element: JsonElement) : ScanPlan =
        { RepoRoot = JsonRead.stringOr "repoRoot" "" element
          ScanRoot = JsonRead.stringOr "scanRoot" "" element
          Guard = JsonRead.stringOr "guard" "" element
          FixtureMode = JsonRead.boolOr "fixtureMode" false element
          Projects = JsonRead.arrayProperty "projects" element |> List.map parseProject
          Files = JsonRead.arrayProperty "files" element |> List.map parseFile
          BannedBaseLines = JsonRead.objectProperties "bannedBaseLines" element |> List.map (fun (name, value) -> name, value.GetString()) |> Map.ofList
          ScrapeBase = JsonRead.objectProperties "scrapeBase" element |> List.map (fun (name, value) -> name, value.GetString()) |> Map.ofList
          FSharpProjects =
            JsonRead.arrayProperty "fsharpProjects" element
            |> List.map (fun item ->
                { RelativePath = JsonRead.stringOr "relativePath" "" item
                  FullPath = JsonRead.stringOr "fullPath" "" item
                  CompileFiles = JsonRead.stringArray "compileFiles" item
                  References = JsonRead.stringArray "references" item
                  Defines = JsonRead.stringArray "defines" item
                  OtherOptions = JsonRead.stringArray "otherOptions" item })
          LoaderPath = JsonRead.stringOr "loaderPath" "" element
          LoaderReferences = JsonRead.stringArray "loaderReferences" element
          SelfTestCases = JsonRead.stringArray "selfTestCases" element }

    type private ConfigOptions(options: ImmutableDictionary<string, string>) =
        inherit AnalyzerConfigOptions()
        override _.TryGetValue(key, value: byref<string>) = options.TryGetValue(key, &value)

    type private ConfigProvider(set: AnalyzerConfigSet) =
        inherit AnalyzerConfigOptionsProvider()
        member private _.ForPath path = ConfigOptions(set.GetOptionsForSourcePath(path).AnalyzerOptions) :> AnalyzerConfigOptions
        override this.GetOptions(tree: SyntaxTree) = this.ForPath tree.FilePath
        override this.GetOptions(text: AdditionalText) = this.ForPath text.Path
        override _.GlobalOptions = ConfigOptions(set.GlobalConfigOptions.AnalyzerOptions) :> AnalyzerConfigOptions

    type private ProjectAdditionalText(path: string, contents: string) =
        inherit AdditionalText()
        let text = SourceText.From(contents, Encoding.UTF8)
        override _.Path = path
        override _.GetText(_cancellationToken: System.Threading.CancellationToken) = text

    type private AnalyzerLoadContext(directory, resolve: AssemblyLoadContext -> AssemblyName -> Assembly) =
        inherit AssemblyLoadContext("ghcp-analyzers:" + directory, false)
        override this.Load(name) = resolve this name

    let private contexts = Dictionary<string, AnalyzerLoadContext>(pathComparer)

    let private loadAnalyzerDirectory (assemblyPath: string) : Assembly =
        let fullPath = Path.GetFullPath assemblyPath
        let directory = Path.GetDirectoryName fullPath
        let context =
            lock contexts (fun () ->
                match contexts.TryGetValue directory with
                | true, context -> context
                | _ ->
                    let resolve (loadContext: AssemblyLoadContext) (name: AssemblyName) =
                        if String.Equals(name.Name, "Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase) then typeof<Compilation>.Assembly
                        elif String.Equals(name.Name, "Microsoft.CodeAnalysis.CSharp", StringComparison.OrdinalIgnoreCase) then typeof<CSharpCompilation>.Assembly
                        else
                            let candidate = Path.Combine(directory, name.Name + ".dll")
                            if File.Exists candidate then loadContext.LoadFromAssemblyPath candidate else null
                    let context = AnalyzerLoadContext(directory, resolve)
                    contexts.Add(directory, context)
                    context)
        // Assembly resolution may reenter the loader; don't hold the directory cache lock.
        context.LoadFromAssemblyPath fullPath

    let private analyzerLoader =
        { new IAnalyzerAssemblyLoader with
            member _.AddDependencyLocation(_path) = ()
            member _.LoadFromPath(path) = loadAnalyzerDirectory path }

    let analyzerReference path = AnalyzerFileReference(Path.GetFullPath path, analyzerLoader)

    let private metadataCache = Dictionary<string, struct (string * PortableExecutableReference)>(StringComparer.Ordinal)
    let private metadataGate = obj()

    let private analyzerComponents path =
        let failures = ResizeArray<string>()
        let generators, suppressors =
            if not (File.Exists path) then
                failures.Add "file does not exist"
                [], []
            else
                // AnalyzerFileReference caches its instances; share only the loaded assembly.
                let reference = analyzerReference path
                reference.AnalyzerLoadFailed.Add(fun failure -> failures.Add failure.Message)
                let generators = reference.GetGenerators(LanguageNames.CSharp) |> Seq.toList
                let suppressors =
                    [ for analyzer in reference.GetAnalyzers(LanguageNames.CSharp) do
                          match analyzer with
                          | :? DiagnosticSuppressor as suppressor -> yield suppressor
                          | _ -> () ]
                generators, suppressors
        generators, suppressors, List.ofSeq failures

    let private requireIdentity path expected identity =
        if expected <> Some identity then
            failwithf "metadata reference '%s' changed since the MSBuild query or has no captured identity" path

    let private readMetadataReference path =
        use stream = File.OpenRead path
        use pe = new PEReader(stream, PEStreamOptions.LeaveOpen)
        let reader = pe.GetMetadataReader()
        let stamp mvid = sprintf "%O/%d/%d" mvid stream.Length (File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks)
        let identity = stamp (reader.GetGuid(reader.GetModuleDefinition().Mvid))
        lock metadataGate (fun () ->
            match metadataCache.TryGetValue path with
            | true, struct (cachedIdentity, _) when cachedIdentity = identity -> ()
            | _ ->
                stream.Position <- 0L
                let metadata = AssemblyMetadata.CreateFromStream(stream, PEStreamOptions.LeaveOpen ||| PEStreamOptions.PrefetchMetadata)
                if stamp (metadata.GetModules().[0].GetModuleVersionId()) <> identity then
                    metadata.Dispose()
                    failwithf "metadata reference '%s' changed while it was being read" path
                metadataCache.[path] <- struct (identity, metadata.GetReference(filePath = path)))
        identity

    type private ModelCache(compilation: CSharpCompilation) =
        let gate = obj()
        let models = Dictionary<SyntaxTree, Lazy<SemanticModel>>()

        member _.Model(tree: SyntaxTree) =
            lock gate (fun () ->
                match models.TryGetValue tree with
                | true, model -> model
                | false, _ ->
                    let model = lazy (compilation.GetSemanticModel(tree, true))
                    models.Add(tree, model)
                    model)

        member _.Clear() =
            lock gate (fun () ->
                let hadModels = models.Count > 0
                models.Clear()
                hadModels)

    type private CompiledProject =
        { Compilation: CSharpCompilation
          OriginalTrees: SyntaxTree list
          Models: ModelCache
          AdditionalFiles: ImmutableArray<AdditionalText>
          Diagnostics: ImmutableArray<Diagnostic>
          GeneratorDiagnostics: ImmutableArray<Diagnostic>
          Metrics: CompilerMetrics
          Findings: RuleFinding list }

    type private ReferenceInput =
        | Project of CSharpCompilation * string list
        | Metadata of string * string * string list
        | Unresolved of string * string option

    // The matrix still audits every evaluated cell. Compile and analyze only when what Roslyn
    // consumes changes, including same-path snapshots and transitive project compilations.
    [<NoComparison>]
    type private CompilationInput =
        { ProjectPath: string
          AssemblyName: string
          ParseOptions: CSharpParseOptions
          CompileOptions: CSharpCompilationOptions
          Sources: (string * string * bool * string option) list
          FixtureSources: (string * string) list
          ReferenceResolution: string * string
          References: ReferenceInput list
          GeneratorRoot: string
          Analyzers: string list
          AdditionalFiles: (string * string option) list
          EditorConfigs: (string * string option) list }

    let readInput (project: ProjectPlan) (readFile: string -> string option) path =
        match project.Snapshots.TryFind path with
        | Some _ as snapshot -> snapshot
        | None -> readFile path

    type private CellKeyComparer() =
        interface IEqualityComparer<struct (string * string * string)> with
            member _.Equals(struct (pathA, configurationA, ridA), struct (pathB, configurationB, ridB)) =
                pathComparer.Equals(pathA, pathB)
                && String.Equals(configurationA, configurationB, StringComparison.Ordinal)
                && String.Equals(ridA, ridB, StringComparison.Ordinal)

            member _.GetHashCode(struct (path, configuration, rid)) =
                HashCode.Combine(
                    pathComparer.GetHashCode path,
                    StringComparer.Ordinal.GetHashCode configuration,
                    StringComparer.Ordinal.GetHashCode rid)

    // One compilation per project and build cell, replaced when what Roslyn consumes changes. The
    // server lives across scans, so the cache must be bounded by the evaluated matrix (a handful of
    // cells), never by the number of distinct inputs a session sees: an edited file used to leave the
    // previous full compilation of every dependent project behind.
    let private maxCachedCells = 8

    let private compilationCache =
        Dictionary<struct (string * string * string), struct (CompilationInput * Lazy<CompiledProject>)>(CellKeyComparer())

    let private cacheGate = obj()
    let private cachedCells = ResizeArray<string * string>()
    let private cellProjects = Dictionary<string * string, HashSet<string>>()
    let private activeCells = HashSet<string * string>()
    let private protectedCells = HashSet<string * string>()

    let private compilationInput project (fixture: FixtureOverride list) readFile readMetadata (dependencies: Dictionary<string, CSharpCompilation>) =
        let read = readInput project readFile
        let generated = propertyString "GhcpCompilerGeneratedDirectory" project
        { ProjectPath = project.FullPath
          AssemblyName = propertyString "AssemblyName" project
          ParseOptions = parseOptions project
          CompileOptions = compileOptions (not fixture.IsEmpty) project
          Sources =
            [ for path, relative, generated in project.CompileFiles -> path, relative, generated, read path ]
          FixtureSources = [ for item in fixture -> item.FullPath, item.Text ]
          ReferenceResolution = propertyString "AssemblySearchPaths" project, propertyString "GhcpResolvedReferencePaths" project
          References =
            [ for path, fromProject, kind, aliases, expected in project.References do
                  if kind = "ProjectReference" then
                      match fromProject with
                      | Some source ->
                          match dependencies.TryGetValue source with
                          | true, compilation -> yield Project(compilation, List.ofSeq aliases)
                          | false, _ -> yield Unresolved(path, fromProject)
                      | None -> yield Unresolved(path, None)
                  else
                      yield Metadata(path, readMetadata path expected, List.ofSeq aliases) ]
          GeneratorRoot = if generated = "" then propertyString "GhcpCompilerOutputDirectory" project else Path.TrimEndingDirectorySeparator generated
          Analyzers = List.distinct project.Analyzers
          AdditionalFiles = [ for path in project.AdditionalFiles -> path, read path ]
          EditorConfigs = [ for path in project.EditorConfigFiles -> path, read path ] }

    let runGenerators (compilation: CSharpCompilation) (parse: CSharpParseOptions) (additional: ImmutableArray<AdditionalText>)
                      (optionsProvider: AnalyzerConfigOptionsProvider) (driverOptions: GeneratorDriverOptions)
                      (generators: ISourceGenerator seq) =
        let driver = CSharpGeneratorDriver.Create(generators, additional, parse, optionsProvider, driverOptions)
        let mutable updated = null
        let mutable diagnostics = ImmutableArray<Diagnostic>.Empty
        let run = driver.RunGeneratorsAndUpdateCompilation(compilation, &updated, &diagnostics)
        let generatorDiagnostics = run.GetRunResult().Diagnostics.AddRange diagnostics |> Seq.distinct |> ImmutableArray.CreateRange
        updated :?> CSharpCompilation, generatorDiagnostics

    let generatorFailures diagnostics =
        diagnostics |> Seq.filter (fun (diagnostic: Diagnostic) -> diagnostic.Severity >= DiagnosticSeverity.Warning)

    let parseErrors (compilation: CSharpCompilation) =
        compilation.GetParseDiagnostics() |> Seq.filter (fun diagnostic -> diagnostic.Severity = DiagnosticSeverity.Error)

    let private buildProject (project: ProjectPlan) (input: CompilationInput) =
        let failures = ResizeArray<RuleFinding>()
        let report rule path message = failures.Add { Rule = rule; Path = path; Line = 0; Message = message }
        let parse = input.ParseOptions
        let fixture = not input.FixtureSources.IsEmpty
        let originalTrees = ResizeArray<SyntaxTree>()
        let trees = ResizeArray<SyntaxTree>()
        let visited = HashSet<string>(pathComparer)
        for path, relative, generated, contents in input.Sources do
            match contents with
            | None -> report "SCAN.compilation-error" relative (sprintf "Compile item is missing in %s" project.RelativePath)
            | Some text when (not fixture || generated) && visited.Add path ->
                let tree = CSharpSyntaxTree.ParseText(text, parse, path, Encoding.UTF8)
                trees.Add tree
                if not generated then originalTrees.Add tree
            | Some _ -> ()
        for path, text in input.FixtureSources do
            if visited.Add path then
                let tree = CSharpSyntaxTree.ParseText(text, parse, path, Encoding.UTF8)
                originalTrees.Add tree
                trees.Add tree

        let references = ResizeArray<MetadataReference>()
        for reference in input.References do
            match reference with
            | Project(dependency, aliases) -> references.Add(dependency.ToMetadataReference(aliases = ImmutableArray.CreateRange aliases))
            | Metadata(path, identity, aliases) ->
                let reference =
                    lock metadataGate (fun () ->
                        match metadataCache.TryGetValue path with
                        | true, struct (cachedIdentity, reference) when cachedIdentity = identity -> reference
                        | _ -> failwithf "metadata reference '%s' has no cached identity %s" path identity)
                references.Add(if aliases.IsEmpty then reference else reference.WithAliases aliases)
            | Unresolved(_, Some source) -> report "SCAN.host" project.RelativePath (sprintf "project reference '%s' has no scanned compilation" source)
            | Unresolved(path, None) -> report "SCAN.host" project.RelativePath (sprintf "ProjectReference '%s' lacks MSBuildSourceProjectFile" path)

        let configs =
            [ for path, contents in input.EditorConfigs do
                  match contents with
                  | Some text -> yield AnalyzerConfig.Parse(text, path)
                  | None -> report "SCAN.host" project.RelativePath (sprintf "EditorConfigFiles item is missing: %s" path) ]
        let optionsProvider = ConfigProvider(AnalyzerConfigSet.Create configs)
        let additional =
            [ for path, contents in input.AdditionalFiles do
                  match contents with
                  | Some text -> yield ProjectAdditionalText(path, text) :> AdditionalText
                  | None -> report "SCAN.host" project.RelativePath (sprintf "AdditionalFiles item is missing: %s" path) ]
            |> ImmutableArray.CreateRange<AdditionalText>
        let options = input.CompileOptions
        // Capture raw generator diagnostics before project warning filters can hide them.
        let generatorOptions = options.WithGeneralDiagnosticOption(ReportDiagnostic.Default)
                                      .WithSpecificDiagnosticOptions(ImmutableDictionary<string, ReportDiagnostic>.Empty)
        let compilation = CSharpCompilation.Create(input.AssemblyName, trees, references, generatorOptions)
        let generators = ResizeArray<ISourceGenerator>()
        let suppressors = ResizeArray<DiagnosticAnalyzer>()
        for path in input.Analyzers do
            let sources, activeSuppressors, errors = analyzerComponents path
            generators.AddRange sources
            for suppressor in activeSuppressors do suppressors.Add suppressor
            for message in errors do
                report "SCAN.host" project.RelativePath (sprintf "analyzer '%s' failed to load: %s" path message)

        let generated, generatorDiagnostics =
            if generators.Count = 0 then compilation, ImmutableArray<Diagnostic>.Empty
            else
                let driverOptions = GeneratorDriverOptions(baseDirectory = input.GeneratorRoot)
                runGenerators compilation parse additional optionsProvider driverOptions generators
        let final = generated.WithOptions options
        let diagnostics =
            if suppressors.Count = 0 then final.GetDiagnostics()
            else
                let analyzerOptions = AnalyzerOptions(additional, optionsProvider)
                let withAnalyzers = CompilationWithAnalyzers(final, ImmutableArray.CreateRange suppressors, analyzerOptions)
                withAnalyzers.GetAllDiagnosticsAsync().GetAwaiter().GetResult()
        HostMemory.sample ()
        { Compilation = final
          OriginalTrees = List.ofSeq originalTrees
          Models = ModelCache(final)
          AdditionalFiles = additional
          Diagnostics = diagnostics
          GeneratorDiagnostics = generatorDiagnostics
          Metrics = { Compile = project.CompileFiles.Length; Analyzers = input.Analyzers.Length
                      Generators = generators.Count; GeneratedTrees = (generated.SyntaxTrees |> Seq.length) - trees.Count
                      GeneratorDiagnostics = generatorDiagnostics.Length }
          Findings = List.ofSeq failures }

    let private cachedProject (project: ProjectPlan) input =
        // Resolve inputs and dependencies before entering this lazy. Its factory never waits on
        // another cell: the lock only guards the dictionary, and each cell keeps its own entry.
        let key = struct (project.FullPath, project.Configuration, project.Rid)
        let cell = project.Configuration, project.Rid

        let touch () =
            let index = cachedCells.IndexOf cell
            if index >= 0 then cachedCells.RemoveAt index
            cachedCells.Add cell

        let clearModels cell =
            match cellProjects.TryGetValue cell with
            | true, paths ->
                for path in paths do
                    match compilationCache.TryGetValue(struct (path, fst cell, snd cell)) with
                    | true, struct (_, built) when built.IsValueCreated -> built.Value.Models.Clear() |> ignore
                    | _ -> ()
            | false, _ -> ()

        let evictCell cell =
            cachedCells.Remove cell |> ignore
            match cellProjects.TryGetValue cell with
            | true, paths ->
                for path in paths do compilationCache.Remove(struct (path, fst cell, snd cell)) |> ignore
                cellProjects.Remove cell |> ignore
            | false, _ -> ()

        let keepCells current =
            let evictable cell = cell <> current && not (activeCells.Contains cell)
            let rec evict () =
                if cachedCells.Count > maxCachedCells then
                    let candidate =
                        cachedCells
                        |> Seq.tryFind (fun cell -> evictable cell && not (protectedCells.Contains cell))
                        |> Option.orElseWith (fun () -> cachedCells |> Seq.tryFind evictable)
                    match candidate with
                    | Some victim ->
                        clearModels victim
                        evictCell victim
                        evict ()
                    | None -> false
                else false
            evict ()

        let mutable evicted = false
        let entry =
            lock cacheGate (fun () ->
                match compilationCache.TryGetValue key with
                | true, struct (cachedInput, cached) when cachedInput = input ->
                    touch ()
                    cached
                | _ ->
                    let created = lazy (buildProject project input)
                    compilationCache.[key] <- struct (input, created)
                    match cellProjects.TryGetValue cell with
                    | true, paths -> paths.Add project.FullPath |> ignore
                    | false, _ -> cellProjects.Add(cell, HashSet<string>([ project.FullPath ], pathComparer))
                    touch ()
                    evicted <- keepCells cell
                    created)
        if evicted then HostMemory.collectGarbage ()

        let evict () =
            lock cacheGate (fun () ->
                match compilationCache.TryGetValue key with
                | true, struct (_, cached) when obj.ReferenceEquals(cached, entry) ->
                    compilationCache.Remove key |> ignore
                    match cellProjects.TryGetValue cell with
                    | true, paths -> paths.Remove project.FullPath |> ignore
                    | false, _ -> ()
                | _ -> ())

        try
            let built = entry.Value
            // An unresolved reference or missing input is not evidence for cross-cell reuse.
            if not built.Findings.IsEmpty then evict ()
            built
        with _ ->
            evict ()
            reraise ()

    let private hostFinding (project: ProjectPlan) (ex: exn) =
        { Rule = "SCAN.host"; Path = project.RelativePath; Line = 0; Message = ex.Message }

    /// Semantic models live only for the chunk being consumed: they are dropped at request start
    /// for unrelated cells and after a scan's chunk has been walked, while compilations stay cached.
    let private clearModelsWhere (shouldClear: (string * string) -> bool) (collect: bool) =
        let cleared =
            lock cacheGate (fun () ->
                let mutable cleared = false
                for cell in List.ofSeq cellProjects.Keys do
                    if shouldClear cell then
                        match cellProjects.TryGetValue cell with
                        | true, paths ->
                            for path in paths do
                                match compilationCache.TryGetValue(struct (path, fst cell, snd cell)) with
                                | true, struct (_, built) when built.IsValueCreated ->
                                    if built.Value.Models.Clear() then cleared <- true
                                | _ -> ()
                        | false, _ -> ()
                cleared)
        if cleared && collect then HostMemory.collectGarbage ()

    let retainSemanticModels (projects: ProjectPlan list) =
        let keep = HashSet<string * string>()
        for project in projects do keep.Add(project.Configuration, project.Rid) |> ignore
        clearModelsWhere (fun cell -> not (keep.Contains cell)) true

    /// FCS project checks need several GiB; drop every cached Roslyn cell before they run so the
    /// scrape request does not stack on top of the C# matrix.
    let clearCompilationCache () =
        let cleared =
            lock cacheGate (fun () ->
                let hadCells = cellProjects.Count > 0
                for cell in List.ofSeq cellProjects.Keys do
                    match cellProjects.TryGetValue cell with
                    | true, paths ->
                        for path in paths do
                            match compilationCache.TryGetValue(struct (path, fst cell, snd cell)) with
                            | true, struct (_, built) when built.IsValueCreated -> built.Value.Models.Clear() |> ignore
                            | _ -> ()
                    | false, _ -> ()
                compilationCache.Clear()
                cachedCells.Clear()
                cellProjects.Clear()
                hadCells)
        if cleared then HostMemory.collectGarbage ()

    let private compileCell readFile readMetadata (fixtureByProject: Map<string, FixtureOverride list>) (projects: ProjectPlan list) =
        let compiled = Dictionary<string, CSharpCompilation>(pathComparer)
        let affected = HashSet<string>(pathComparer)
        [ for project in projects do
              let outcome =
                  try
                      let fixture = fixtureByProject.TryFind project.RelativePath |> Option.defaultValue []
                      let usesFixture =
                          not fixture.IsEmpty
                          || (project.References |> List.exists (fun (_, dependency, kind, _, _) ->
                              kind = "ProjectReference" && Option.exists affected.Contains dependency))
                      let input = compilationInput project fixture readFile readMetadata compiled
                      let built =
                          if usesFixture then
                              affected.Add project.FullPath |> ignore
                              buildProject project input
                          else cachedProject project input
                      compiled.Add(project.FullPath, built.Compilation)
                      Ok built
                  with ex -> Error(hostFinding project ex)
              yield project, outcome ]

    /// Reads shared by every cell of one scan, so each path is read once per scan.
    type private ScanReads =
        { FileTexts: ConcurrentDictionary<string, Lazy<string option>>
          MetadataInputs: ConcurrentDictionary<string, Lazy<string>> }

    let private readScanMetadata (reads: ScanReads) path expected =
        let identity = reads.MetadataInputs.GetOrAdd(path, fun key -> lazy (readMetadataReference key)).Value
        // A cell's stale expectation must not poison the shared disk observation.
        requireIdentity path expected identity
        identity

    let private readScanFile (reads: ScanReads) path =
        reads.FileTexts.GetOrAdd(path, fun key -> lazy (if File.Exists key then Some(File.ReadAllText key) else None)).Value

    let private buildCell
        (plan: ScanPlan)
        (reads: ScanReads)
        (fixtureByProject: Map<string, FixtureOverride list>)
        (files: Dictionary<string, FilePlan>)
        (diagnosticPaths: Dictionary<string, string>)
        (projects: ProjectPlan list)
        : CompilationSet =
        let findings = ResizeArray<RuleFinding>()
        let results = ResizeArray<ProjectPlan * CSharpCompilation * ImmutableArray<Diagnostic>>()
        let sources = ResizeArray<ScanSource>()
        let emit rule (project: ProjectPlan) (diagnostic: Diagnostic) =
            let span = diagnostic.Location.GetLineSpan()
            let path =
                if not span.IsValid || String.IsNullOrEmpty span.Path then
                    project.RelativePath
                else
                    match diagnosticPaths.TryGetValue span.Path with
                    | true, value -> value
                    | _ -> project.RelativePath
            findings.Add
                { Rule = rule; Path = path; Line = RuleLocation.lineOfLocation diagnostic.Location
                  Message = sprintf "%s: %s" diagnostic.Id (diagnostic.GetMessage()) }

        let sourceLiteral = plan.Guard = "source-literal-guard"
        let metrics = Dictionary<CSharpCompilation, CompilerMetrics>()
        let additionalFiles = Dictionary<CSharpCompilation, ImmutableArray<AdditionalText>>()
        let cell = compileCell (readScanFile reads) (readScanMetadata reads) fixtureByProject projects

        for project, outcome in cell do
            match outcome with
            | Error finding -> findings.Add finding
            | Ok built ->
                try
                    results.Add(project, built.Compilation, built.Diagnostics)
                    if additionalFiles.TryAdd(built.Compilation, built.AdditionalFiles) then
                        findings.AddRange built.Findings
                        let rule defaultRule = if sourceLiteral then defaultRule else "SCAN.compilation-error"
                        let parsed =
                            if sourceLiteral then
                                metrics.Add(built.Compilation, built.Metrics)
                                let errors = HashSet<Diagnostic>(parseErrors built.Compilation)
                                for diagnostic in errors do emit "SCAN.parse" project diagnostic
                                Some errors
                            else None
                        for diagnostic in built.Diagnostics do
                            if (diagnostic.Severity = DiagnosticSeverity.Error || diagnostic.Id = "AD0001" || diagnostic.Id = "AD0002")
                               && not (parsed |> Option.exists (fun errors -> errors.Contains diagnostic)) then
                                emit (rule "SCAN.unbound") project diagnostic
                        for diagnostic in generatorFailures built.GeneratorDiagnostics do
                            emit (rule "SCAN.generator-failed") project diagnostic
                        for tree in built.OriginalTrees do
                            match files.TryGetValue tree.FilePath with
                            | true, file ->
                                sources.Add
                                    { File = file; Tree = tree; Compilation = built.Compilation
                                      SemanticModel = built.Models.Model(tree).Value }
                            | _ -> ()
                with ex -> findings.Add(hostFinding project ex)

        { Projects = List.ofSeq results; Sources = List.ofSeq sources
          AdditionalFiles = additionalFiles; Metrics = metrics; Findings = List.ofSeq findings }

    /// Compiles the matrix in chunks of up to four cells and yields cells in input order. The caller
    /// consumes one cell's findings and sources before pulling the next, so only the current chunk's
    /// semantic models and generated inputs are in flight.
    let compileCells (plan: ScanPlan) (overrides: FixtureOverride list) : CompilationSet seq =
        let reads =
            { FileTexts = ConcurrentDictionary<string, Lazy<string option>>(pathComparer)
              MetadataInputs = ConcurrentDictionary<string, Lazy<string>>() }
        let fixtureByProject =
            overrides |> List.groupBy (fun item -> item.ProjectRelativePath) |> Map.ofList
        let files = Dictionary<string, FilePlan>(pathComparer)
        let diagnosticPaths = Dictionary<string, string>(pathComparer)

        for file in plan.Files do
            files.[file.FullPath] <- file
            diagnosticPaths.[file.FullPath] <- file.RelativePath

        for project in plan.Projects do
            for path, relative, _ in project.CompileFiles do diagnosticPaths.[path] <- relative

        let cells : ((string * string) option * ProjectPlan list) list =
            match plan.Projects |> List.groupBy (fun project -> project.Configuration, project.Rid) with
            | [] ->
                // A plan with no project (an XML-only fixture, for example) still has file-level
                // rules to run: yield the single empty cell the merged result used to produce.
                [ (None, []) ]
            | groups -> groups |> List.map (fun (cell, projects) -> (Some cell, projects))
        let workers = max 1 (min 4 Environment.ProcessorCount)
        let chunks = cells |> List.chunkBySize workers
        seq {
            for chunkIndex in 0 .. chunks.Length - 1 do
                let chunk = chunks.[chunkIndex]
                let chunkCells = chunk |> List.choose fst |> Set.ofList
                let future = HashSet<string * string>()
                for cell, _ in chunks |> List.skip chunkIndex |> List.collect id do
                    cell |> Option.iter (fun key -> future.Add key |> ignore)
                lock cacheGate (fun () ->
                    activeCells.Clear()
                    for cell in chunk do cell |> fst |> Option.iter (fun key -> activeCells.Add key |> ignore)
                    protectedCells.Clear()
                    for cell in future do protectedCells.Add cell |> ignore)
                let compiled =
                    chunk |> List.map (fun (_, projects) -> async { return buildCell plan reads fixtureByProject files diagnosticPaths projects })
                    |> Async.Parallel
                    |> Async.RunSynchronously
                for index in 0 .. compiled.Length - 1 do
                    let cell = compiled.[index]
                    compiled.[index] <- Unchecked.defaultof<CompilationSet>
                    yield cell
                clearModelsWhere chunkCells.Contains (not plan.FixtureMode)
        }

    /// A source no cell compiled is a host problem, and only the last cell knows that no cell
    /// compiled it: the check runs over the whole matrix, never per cell.
    let coverageFindings (plan: ScanPlan) (covered: HashSet<string>) : RuleFinding list =
        if plan.FixtureMode then
            []
        else
            [ for file in plan.Files do
                  if file.Kind = "cs" && not (covered.Contains file.FullPath) then
                      yield
                          { Rule = "SCAN.host"; Path = file.RelativePath; Line = 0
                            Message = "no scanned project compiles this source in the build matrix" } ]

    /// Every cell merged into one set, for the source-literal report that consumes the whole graph.
    let buildCompilations (plan: ScanPlan) (overrides: FixtureOverride list) : CompilationSet =
        let findings = ResizeArray<RuleFinding>()
        let results = ResizeArray<ProjectPlan * CSharpCompilation * ImmutableArray<Diagnostic>>()
        let sources = ResizeArray<ScanSource>()
        let additionalFiles = Dictionary<CSharpCompilation, ImmutableArray<AdditionalText>>()
        let metrics = Dictionary<CSharpCompilation, CompilerMetrics>()
        let covered = HashSet<string>(pathComparer)

        for cell in compileCells plan overrides do
            findings.AddRange cell.Findings
            results.AddRange cell.Projects
            sources.AddRange cell.Sources

            for KeyValue(compilation, value) in cell.AdditionalFiles do
                additionalFiles.[compilation] <- value

            for KeyValue(compilation, value) in cell.Metrics do
                metrics.[compilation] <- value

            for source in cell.Sources do
                covered.Add source.File.FullPath |> ignore

        findings.AddRange(coverageFindings plan covered)
        { Projects = List.ofSeq results; Sources = List.ofSeq sources
          AdditionalFiles = additionalFiles; Metrics = metrics; Findings = List.ofSeq findings }

    let symbolFullName (symbol: ISymbol) = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)

    let containingTypeName (symbol: ISymbol) =
        if isNull symbol.ContainingType then "" else symbolFullName symbol.ContainingType

    let typeDisplayName (symbolType: ITypeSymbol) =
        if isNull symbolType then "" else symbolFullName symbolType
