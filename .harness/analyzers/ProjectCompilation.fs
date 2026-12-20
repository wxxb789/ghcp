namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Collections.Immutable
open System.IO
open System.Reflection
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
      References: (string * string option * string * ImmutableArray<string>) list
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

type CompilationSet =
    { Projects: (ProjectPlan * CSharpCompilation * ImmutableArray<Diagnostic>) list
      Sources: ScanSource list
      AdditionalFiles: Dictionary<CSharpCompilation, ImmutableArray<AdditionalText>>
      Findings: RuleFinding list }

module ProjectCompilation =

    let pathComparer =
        if OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() then StringComparer.OrdinalIgnoreCase
        else StringComparer.Ordinal

    let private propertyString name (project: ProjectPlan) =
        project.Properties.[name].GetString()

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
                  item.GetProperty("referenceSourceTarget").GetString(), referenceAliases item ]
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
                context
        context.LoadFromAssemblyPath fullPath

    let private analyzerLoader =
        { new IAnalyzerAssemblyLoader with
            member _.AddDependencyLocation(_path) = ()
            member _.LoadFromPath(path) = loadAnalyzerDirectory path }

    let analyzerReference path = AnalyzerFileReference(Path.GetFullPath path, analyzerLoader)

    let private analyzerCache = Dictionary<string, ISourceGenerator list * DiagnosticSuppressor list * string list>(pathComparer)
    let private metadataCache = Dictionary<string, PortableExecutableReference>(pathComparer)

    let private analyzerComponents path =
        match analyzerCache.TryGetValue path with
        | true, value -> value
        | _ ->
            let failures = ResizeArray<string>()
            let generators, suppressors =
                if not (File.Exists path) then
                    failures.Add "file does not exist"
                    [], []
                else
                    let reference = analyzerReference path
                    reference.AnalyzerLoadFailed.Add(fun failure -> failures.Add failure.Message)
                    let generators = reference.GetGenerators(LanguageNames.CSharp) |> Seq.toList
                    let suppressors =
                        [ for analyzer in reference.GetAnalyzers(LanguageNames.CSharp) do
                              match analyzer with
                              | :? DiagnosticSuppressor as suppressor -> yield suppressor
                              | _ -> () ]
                    generators, suppressors
            let result = generators, suppressors, List.ofSeq failures
            analyzerCache.Add(path, result)
            result

    let private metadataReference path (aliases: ImmutableArray<string>) : MetadataReference =
        let reference =
            match metadataCache.TryGetValue path with
            | true, reference -> reference
            | _ ->
                let reference = MetadataReference.CreateFromFile path
                metadataCache.Add(path, reference)
                reference
        if aliases.IsEmpty then reference :> MetadataReference
        else reference.WithAliases aliases :> MetadataReference

    type private CompiledProject =
        { Compilation: CSharpCompilation
          OriginalTrees: (SyntaxTree * Lazy<SemanticModel>) list
          AdditionalFiles: ImmutableArray<AdditionalText>
          Diagnostics: ImmutableArray<Diagnostic>
          GeneratorDiagnostics: ImmutableArray<Diagnostic>
          Findings: RuleFinding list }

    type private ReferenceInput =
        | Project of CSharpCompilation * string list
        | Metadata of string * string list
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
          Analyzers: string list
          AdditionalFiles: (string * string option) list
          EditorConfigs: (string * string option) list }

    let readInput (project: ProjectPlan) (readFile: string -> string option) path =
        match project.Snapshots.TryFind path with
        | Some _ as snapshot -> snapshot
        | None -> readFile path

    let private compilationCache = Dictionary<CompilationInput, CompiledProject>()

    let private compilationInput project (fixture: FixtureOverride list) readFile (dependencies: Dictionary<string, CSharpCompilation>) =
        let read = readInput project readFile
        { ProjectPath = project.FullPath
          AssemblyName = propertyString "AssemblyName" project
          ParseOptions = parseOptions project
          CompileOptions = compileOptions (not fixture.IsEmpty) project
          Sources =
            [ for path, relative, generated in project.CompileFiles -> path, relative, generated, read path ]
          FixtureSources = [ for item in fixture -> item.FullPath, item.Text ]
          ReferenceResolution = propertyString "AssemblySearchPaths" project, propertyString "GhcpResolvedReferencePaths" project
          References =
            [ for path, fromProject, kind, aliases in project.References do
                  if kind = "ProjectReference" then
                      match fromProject with
                      | Some source ->
                          match dependencies.TryGetValue source with
                          | true, compilation -> yield Project(compilation, List.ofSeq aliases)
                          | false, _ -> yield Unresolved(path, fromProject)
                      | None -> yield Unresolved(path, None)
                  else
                      yield Metadata(path, List.ofSeq aliases) ]
          Analyzers = List.distinct project.Analyzers
          AdditionalFiles = [ for path in project.AdditionalFiles -> path, read path ]
          EditorConfigs = [ for path in project.EditorConfigFiles -> path, read path ] }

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
            | Metadata(path, aliases) ->
                try references.Add(metadataReference path (ImmutableArray.CreateRange aliases))
                with ex -> report "SCAN.host" project.RelativePath (sprintf "metadata reference '%s' failed to load: %s" path ex.Message)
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
                let driver = CSharpGeneratorDriver.Create(generators, additional, parse, optionsProvider)
                let mutable updated = null
                let mutable diagnostics = ImmutableArray<Diagnostic>.Empty
                let run = driver.RunGeneratorsAndUpdateCompilation(compilation, &updated, &diagnostics)
                let raw = run.GetRunResult().Diagnostics
                updated :?> CSharpCompilation, raw.AddRange diagnostics
        let final = generated.WithOptions options
        let diagnostics =
            if suppressors.Count = 0 then final.GetDiagnostics()
            else
                let analyzerOptions = AnalyzerOptions(additional, optionsProvider)
                let withAnalyzers = CompilationWithAnalyzers(final, ImmutableArray.CreateRange suppressors, analyzerOptions)
                withAnalyzers.GetAllDiagnosticsAsync().GetAwaiter().GetResult()
        { Compilation = final
          OriginalTrees = [ for tree in originalTrees -> tree, lazy (final.GetSemanticModel(tree, true)) ]
          AdditionalFiles = additional
          Diagnostics = diagnostics
          GeneratorDiagnostics = generatorDiagnostics
          Findings = List.ofSeq failures }

    let buildCompilations (plan: ScanPlan) (overrides: FixtureOverride list) : CompilationSet =
        let findings = ResizeArray<RuleFinding>()
        let results = ResizeArray<ProjectPlan * CSharpCompilation * ImmutableArray<Diagnostic>>()
        let sources = ResizeArray<ScanSource>()
        let files = Dictionary<string, FilePlan>(pathComparer)
        let diagnosticPaths = Dictionary<string, string>(pathComparer)
        let fileTexts = Dictionary<string, string option>(pathComparer)
        let readFile path =
            match fileTexts.TryGetValue path with
            | true, value -> value
            | false, _ ->
                let value = if File.Exists path then Some(File.ReadAllText path) else None
                fileTexts.Add(path, value)
                value
        let fixtureByProject =
            overrides |> List.groupBy (fun item -> item.ProjectRelativePath) |> Map.ofList
        for file in plan.Files do
            files.[file.FullPath] <- file
            diagnosticPaths.[file.FullPath] <- file.RelativePath
        for project in plan.Projects do
            for path, relative, _ in project.CompileFiles do diagnosticPaths.[path] <- relative

        let emit (project: ProjectPlan) (diagnostic: Diagnostic) =
            let span = diagnostic.Location.GetLineSpan()
            let path =
                if not span.IsValid || String.IsNullOrEmpty span.Path then
                    project.RelativePath
                else
                    match diagnosticPaths.TryGetValue span.Path with
                    | true, value -> value
                    | _ -> project.RelativePath
            findings.Add
                { Rule = "SCAN.compilation-error"; Path = path; Line = RuleLocation.lineOfLocation diagnostic.Location
                  Message = sprintf "%s: %s" diagnostic.Id (diagnostic.GetMessage()) }

        let additionalFiles = Dictionary<CSharpCompilation, ImmutableArray<AdditionalText>>()
        for _, projects in plan.Projects |> List.groupBy (fun project -> project.Configuration, project.Rid) do
            let compiled = Dictionary<string, CSharpCompilation>(pathComparer)
            let affected = HashSet<string>(pathComparer)
            for project in projects do
                try
                    let fixture = fixtureByProject.TryFind project.RelativePath |> Option.defaultValue []
                    let usesFixture =
                        not fixture.IsEmpty
                        || (project.References |> List.exists (fun (_, dependency, kind, _) ->
                            kind = "ProjectReference" && Option.exists affected.Contains dependency))
                    let input = compilationInput project fixture readFile compiled
                    let built =
                        if usesFixture then
                            affected.Add project.FullPath |> ignore
                            buildProject project input
                        else
                            match compilationCache.TryGetValue input with
                            | true, cached -> cached
                            | _ ->
                                let value = buildProject project input
                                // An unresolved reference or missing input is not evidence for cross-cell reuse.
                                if value.Findings.IsEmpty then compilationCache.Add(input, value)
                                value
                    compiled.Add(project.FullPath, built.Compilation)
                    results.Add(project, built.Compilation, built.Diagnostics)
                    if additionalFiles.TryAdd(built.Compilation, built.AdditionalFiles) then
                        findings.AddRange built.Findings
                        for diagnostic in built.Diagnostics do
                            if diagnostic.Severity = DiagnosticSeverity.Error || diagnostic.Id = "AD0001" || diagnostic.Id = "AD0002" then emit project diagnostic
                        for diagnostic in built.GeneratorDiagnostics do
                            if diagnostic.Severity >= DiagnosticSeverity.Warning then emit project diagnostic
                        for tree, model in built.OriginalTrees do
                            match files.TryGetValue tree.FilePath with
                            | true, file ->
                                sources.Add
                                    { File = file; Tree = tree; Compilation = built.Compilation
                                      SemanticModel = model.Value }
                            | _ -> ()
                with ex ->
                    findings.Add { Rule = "SCAN.host"; Path = project.RelativePath; Line = 0; Message = ex.Message }

        if not plan.FixtureMode then
            let covered = HashSet<string>(sources |> Seq.map (fun source -> source.File.FullPath), pathComparer)
            for file in plan.Files do
                if file.Kind = "cs" && not (covered.Contains file.FullPath) then
                    findings.Add
                        { Rule = "SCAN.host"; Path = file.RelativePath; Line = 0
                          Message = "no scanned project compiles this source in the build matrix" }
        { Projects = List.ofSeq results; Sources = List.ofSeq sources
          AdditionalFiles = additionalFiles; Findings = List.ofSeq findings }

    let symbolFullName (symbol: ISymbol) = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)

    let containingTypeName (symbol: ISymbol) =
        if isNull symbol.ContainingType then "" else symbolFullName symbol.ContainingType

    let typeDisplayName (symbolType: ITypeSymbol) =
        if isNull symbolType then "" else symbolFullName symbolType
