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
      EditorConfigFiles: string list }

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
      Evaluations: JsonElement list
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
      Findings: RuleFinding list }

module ProjectCompilation =

    let private pathComparer =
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
        let nullable =
            match propertyString "Nullable" project with
            | value when String.Equals(value, "enable", StringComparison.OrdinalIgnoreCase) -> NullableContextOptions.Enable
            | value when String.Equals(value, "warnings", StringComparison.OrdinalIgnoreCase) -> NullableContextOptions.Warnings
            | value when String.Equals(value, "annotations", StringComparison.OrdinalIgnoreCase) -> NullableContextOptions.Annotations
            | _ -> NullableContextOptions.Disable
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
            generalDiagnosticOption = (if all then ReportDiagnostic.Error else ReportDiagnostic.Default),
            specificDiagnosticOptions = specific,
            nullableContextOptions = nullable,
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
          EditorConfigFiles = JsonRead.stringArray "editorConfigFiles" element }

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
          Evaluations = JsonRead.arrayProperty "evaluations" element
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

    type private ProjectAdditionalText(path: string) =
        inherit AdditionalText()
        override _.Path = path
        override _.GetText(_cancellationToken: System.Threading.CancellationToken) = SourceText.From(File.ReadAllText path, Encoding.UTF8)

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
          OriginalTrees: SyntaxTree list
          Diagnostics: ImmutableArray<Diagnostic>
          GeneratorDiagnostics: ImmutableArray<Diagnostic>
          Findings: RuleFinding list }

    let private compilationCache = Dictionary<string, CompiledProject>(pathComparer)

    let private buildProject (project: ProjectPlan) (fixtureFiles: FixtureOverride list) (dependencies: Dictionary<string, CSharpCompilation>) =
        let failures = ResizeArray<RuleFinding>()
        let report rule path message = failures.Add { Rule = rule; Path = path; Line = 0; Message = message }
        let parse = parseOptions project
        let fixture = not fixtureFiles.IsEmpty
        let originalTrees = ResizeArray<SyntaxTree>()
        let trees = ResizeArray<SyntaxTree>()
        let visited = HashSet<string>(pathComparer)
        for path, relative, generated in project.CompileFiles do
            if not (File.Exists path) then
                report "SCAN.compilation-error" relative (sprintf "Compile item is missing in %s" project.RelativePath)
            elif (not fixture || generated) && visited.Add path then
                let tree = CSharpSyntaxTree.ParseText(File.ReadAllText path, parse, path, Encoding.UTF8)
                trees.Add tree
                if not generated then originalTrees.Add tree
        for item in fixtureFiles do
            if visited.Add item.FullPath then
                let tree = CSharpSyntaxTree.ParseText(item.Text, parse, item.FullPath, Encoding.UTF8)
                originalTrees.Add tree
                trees.Add tree

        let references = ResizeArray<MetadataReference>()
        for path, sourceProject, kind, aliases in project.References do
            if kind = "ProjectReference" then
                match sourceProject with
                | None -> report "SCAN.host" project.RelativePath (sprintf "ProjectReference '%s' lacks MSBuildSourceProjectFile" path)
                | Some source ->
                    match dependencies.TryGetValue source with
                    | true, dependency -> references.Add(dependency.ToMetadataReference(aliases = aliases))
                    | _ -> report "SCAN.host" project.RelativePath (sprintf "project reference '%s' has no scanned compilation" source)
            else
                try references.Add(metadataReference path aliases)
                with ex -> report "SCAN.host" project.RelativePath (sprintf "metadata reference '%s' failed to load: %s" path ex.Message)

        let configs =
            [ for path in project.EditorConfigFiles do
                  if File.Exists path then yield AnalyzerConfig.Parse(File.ReadAllText path, path)
                  else report "SCAN.host" project.RelativePath (sprintf "EditorConfigFiles item is missing: %s" path) ]
        let optionsProvider = ConfigProvider(AnalyzerConfigSet.Create configs)
        let additional =
            [ for path in project.AdditionalFiles do
                  if File.Exists path then yield ProjectAdditionalText(path) :> AdditionalText
                  else report "SCAN.host" project.RelativePath (sprintf "AdditionalFiles item is missing: %s" path) ]
        let options = compileOptions fixture project
        // Capture raw generator diagnostics before project warning filters can hide them.
        let generatorOptions = options.WithGeneralDiagnosticOption(ReportDiagnostic.Default)
                                      .WithSpecificDiagnosticOptions(ImmutableDictionary<string, ReportDiagnostic>.Empty)
        let compilation = CSharpCompilation.Create(propertyString "AssemblyName" project, trees, references, generatorOptions)
        let generators = ResizeArray<ISourceGenerator>()
        let suppressors = ResizeArray<DiagnosticAnalyzer>()
        for path in project.Analyzers |> List.distinct do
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
                let analyzerOptions = AnalyzerOptions(ImmutableArray.CreateRange additional, optionsProvider)
                let withAnalyzers = CompilationWithAnalyzers(final, ImmutableArray.CreateRange suppressors, analyzerOptions)
                withAnalyzers.GetAllDiagnosticsAsync().GetAwaiter().GetResult()
        { Compilation = final
          OriginalTrees = List.ofSeq originalTrees
          Diagnostics = diagnostics
          GeneratorDiagnostics = generatorDiagnostics
          Findings = List.ofSeq failures }

    let buildCompilations (plan: ScanPlan) (overrides: FixtureOverride list) : CompilationSet =
        let findings = ResizeArray<RuleFinding>()
        let results = ResizeArray<ProjectPlan * CSharpCompilation * ImmutableArray<Diagnostic>>()
        let sources = ResizeArray<ScanSource>()
        let files = Dictionary<string, FilePlan>(pathComparer)
        let diagnosticPaths = Dictionary<string, string>(pathComparer)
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

        for (configuration, rid), projects in plan.Projects |> List.groupBy (fun project -> project.Configuration, project.Rid) do
            let compiled = Dictionary<string, CSharpCompilation>(pathComparer)
            let affected = HashSet<string>(pathComparer)
            for project in projects do
                try
                    let fixture = fixtureByProject.TryFind project.RelativePath |> Option.defaultValue []
                    let usesFixture =
                        not fixture.IsEmpty
                        || (project.References |> List.exists (fun (_, dependency, kind, _) ->
                            kind = "ProjectReference" && Option.exists affected.Contains dependency))
                    let cacheKey = String.Join("\u0000", [ plan.RepoRoot; configuration; rid; project.FullPath ])
                    let built =
                        if usesFixture then
                            affected.Add project.FullPath |> ignore
                            buildProject project fixture compiled
                        else
                            match compilationCache.TryGetValue cacheKey with
                            | true, cached -> cached
                            | _ ->
                                let value = buildProject project [] compiled
                                compilationCache.Add(cacheKey, value)
                                value
                    compiled.Add(project.FullPath, built.Compilation)
                    results.Add(project, built.Compilation, built.Diagnostics)
                    findings.AddRange built.Findings
                    for diagnostic in built.Diagnostics do
                        if diagnostic.Severity = DiagnosticSeverity.Error || diagnostic.Id = "AD0001" || diagnostic.Id = "AD0002" then emit project diagnostic
                    for diagnostic in built.GeneratorDiagnostics do
                        if diagnostic.Severity >= DiagnosticSeverity.Warning then emit project diagnostic
                    for tree in built.OriginalTrees do
                        match files.TryGetValue tree.FilePath with
                        | true, file ->
                            sources.Add
                                { File = file; Tree = tree; Compilation = built.Compilation
                                  SemanticModel = built.Compilation.GetSemanticModel(tree, true) }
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
        { Projects = List.ofSeq results; Sources = List.ofSeq sources; Findings = List.ofSeq findings }

    let symbolFullName (symbol: ISymbol) = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)

    let containingTypeName (symbol: ISymbol) =
        if isNull symbol.ContainingType then "" else symbolFullName symbol.ContainingType

    let typeDisplayName (symbolType: ITypeSymbol) =
        if isNull symbolType then "" else symbolFullName symbolType
