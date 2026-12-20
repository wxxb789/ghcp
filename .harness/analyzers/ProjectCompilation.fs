namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Collections.Immutable
open System.IO
open System.Reflection
open System.Runtime.Loader
open System.Text.Json
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.Diagnostics

type ProjectPlan =
    { RelativePath: string
      FullPath: string
      Properties: Map<string, JsonElement>
      CompileFiles: (string * string * bool) list
      References: (string * string option * string) list
      Analyzers: string list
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
      Defines: string list }

type ScanPlan =
    { RepoRoot: string
      ScanRoot: string
      Guard: string
      FixtureMode: bool
      Projects: ProjectPlan list
      Files: FilePlan list
      Evaluations: JsonElement list
      BannedBaseLines: string list
      FSharpProjects: FSharpProjectPlan list }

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

    type private OptionsMap(options: ImmutableDictionary<string, string>) =
        inherit AnalyzerConfigOptions()

        override _.TryGetValue(key: string, value: byref<string>) : bool =
            match options.TryGetValue key with
            | true, found ->
                value <- found
                true
            | _ -> false

    type private OptionsProvider(configSet: AnalyzerConfigSet option) =
        inherit AnalyzerConfigOptionsProvider()

        let empty = ImmutableDictionary<string, string>.Empty

        override _.GetOptions(_tree: SyntaxTree) : AnalyzerConfigOptions =
            match configSet with
            | Some set ->
                let result = set.GetOptionsForSourcePath _tree.FilePath
                OptionsMap(result.AnalyzerOptions) :> AnalyzerConfigOptions
            | None -> OptionsMap(empty) :> AnalyzerConfigOptions

        override _.GetOptions(_text: AdditionalText) : AnalyzerConfigOptions =
            OptionsMap(empty) :> AnalyzerConfigOptions

        override _.GlobalOptions =
            match configSet with
            | Some set -> OptionsMap(set.GlobalConfigOptions.AnalyzerOptions) :> AnalyzerConfigOptions
            | None -> OptionsMap(empty) :> AnalyzerConfigOptions

    let private propertyString (name: string) (project: ProjectPlan) : string option =
        match project.Properties.TryFind name with
        | Some value when value.ValueKind = JsonValueKind.String -> Some(value.GetString())
        | _ -> None

    let private propertyText (name: string) (project: ProjectPlan) : ParsedText option =
        project.Properties.TryFind name
        |> Option.map ParsedText.ofJsonString

    let private propertyItems (name: string) (project: ProjectPlan) : string list =
        match propertyText name project with
        | Some text -> MsBuildList.items text
        | None -> []

    let private propertyBool (name: string) (project: ProjectPlan) : bool =
        match propertyText name project with
        | Some value ->
            String.Equals(value.Text, "true", StringComparison.OrdinalIgnoreCase)
            || String.Equals(value.Text, "enable", StringComparison.OrdinalIgnoreCase)
        | None -> false

    let private toStringList (items: string list) : string list =
        items |> List.filter (fun item -> item.Length > 0)

    let parseOptions (project: ProjectPlan) : CSharpParseOptions =
        let langVersion =
            match propertyString "LangVersion" project with
            | Some value ->
                let mutable parsed = LanguageVersion.Default

                if LanguageVersionFacts.TryParse(value, &parsed) then
                    parsed
                else
                    LanguageVersion.Latest
            | None -> LanguageVersion.Default

        let defines = propertyItems "DefineConstants" project

        let mutable features = ImmutableDictionary<string, string>.Empty

        match propertyString "InterceptorsPreviewNamespaces" project with
        | Some value when value.Length > 0 ->
            features <-
                features
                    .Add("InterceptorsNamespaces", value)
                    .Add("InterceptorsPreviewNamespaces", value)
        | _ -> ()

        CSharpParseOptions(langVersion)
            .WithPreprocessorSymbols(defines |> List.toArray)
            .WithDocumentationMode(DocumentationMode.Parse)
            .WithFeatures(features)

    let private nullableOptions (project: ProjectPlan) : NullableContextOptions =
        match propertyText "Nullable" project with
        | Some value ->
            if String.Equals(value.Text, "enable", StringComparison.OrdinalIgnoreCase) then
                NullableContextOptions.Enable
            elif String.Equals(value.Text, "warnings", StringComparison.OrdinalIgnoreCase) then
                NullableContextOptions.Warnings
            elif String.Equals(value.Text, "annotations", StringComparison.OrdinalIgnoreCase) then
                NullableContextOptions.Annotations
            else
                NullableContextOptions.Disable
        | None -> NullableContextOptions.Disable

    let diagnosticsConfiguration (project: ProjectPlan) : bool * string list * string list =
        let treatWarningsAsErrors = propertyBool "TreatWarningsAsErrors" project
        let warningsAsErrors = propertyItems "WarningsAsErrors" project |> toStringList
        let noWarn = propertyItems "NoWarn" project |> toStringList
        treatWarningsAsErrors, warningsAsErrors, noWarn

    let compileOptions (project: ProjectPlan) : CSharpCompilationOptions =
        let treatWarningsAsErrors, warningsAsErrors, noWarn = diagnosticsConfiguration project
        let specific = Dictionary<string, ReportDiagnostic>(StringComparer.OrdinalIgnoreCase)

        let expandIds (ids: string list) : string list =
            [ for id in ids do
                  yield id

                  let mutable number = 0

                  if Int32.TryParse(id, &number) then
                      yield "CS" + id
                      yield "BC" + id ]

        for id in expandIds noWarn do
            specific.[id] <- ReportDiagnostic.Suppress

        for id in expandIds warningsAsErrors do
            specific.[id] <- ReportDiagnostic.Error

        CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            generalDiagnosticOption =
                (if treatWarningsAsErrors then
                     ReportDiagnostic.Error
                 else
                     ReportDiagnostic.Default),
            specificDiagnosticOptions = specific,
            nullableContextOptions = nullableOptions project,
            allowUnsafe = propertyBool "AllowUnsafeBlocks" project
        )

    let parseProject (element: JsonElement) : ProjectPlan =
        let relativePath = JsonRead.stringOr "relativePath" "" element
        let fullPath = JsonRead.stringOr "fullPath" "" element
        let properties = JsonRead.objectProperties "properties" element |> Map.ofList

        let compileFiles =
            JsonRead.arrayProperty "compile" element
            |> List.choose (fun item ->
                match JsonRead.stringProperty "fullPath" item, JsonRead.stringProperty "relativePath" item with
                | Some full, Some relative -> Some(full, relative, JsonRead.boolOr "generated" false item)
                | _ -> None)

        let references =
            JsonRead.arrayProperty "references" element
            |> List.map (fun item ->
                let path = JsonRead.stringOr "path" "" item
                let project = JsonRead.stringProperty "project" item
                let sourceTarget = JsonRead.stringOr "referenceSourceTarget" "" item
                path, project, sourceTarget)

        let analyzers = JsonRead.stringArray "analyzers" element

        let editorConfigFiles =
            JsonRead.stringArray "editorConfigFiles" element
            |> List.map (fun entry ->
                if Path.IsPathRooted entry then
                    entry
                else
                    Path.GetFullPath(Path.Combine(Path.GetDirectoryName fullPath, entry)))

        { RelativePath = relativePath
          FullPath = fullPath
          Properties = properties
          CompileFiles = compileFiles
          References = references
          Analyzers = analyzers
          EditorConfigFiles = editorConfigFiles }

    let parseFile (element: JsonElement) : FilePlan =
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
          BannedBaseLines = JsonRead.stringArray "bannedBaseLines" element
          FSharpProjects =
            JsonRead.arrayProperty "fsharpProjects" element
            |> List.map (fun item ->
                { RelativePath = JsonRead.stringOr "relativePath" "" item
                  FullPath = JsonRead.stringOr "fullPath" "" item
                  CompileFiles = JsonRead.stringArray "compileFiles" item
                  References = JsonRead.stringArray "references" item
                  Defines = JsonRead.stringArray "defines" item }) }

    /// Dependency order: a referenced project compiles before the project referencing it.
    let orderProjects (projects: ProjectPlan list) : ProjectPlan list =
        let byFullPath = Dictionary<string, ProjectPlan>(StringComparer.Ordinal)

        for project in projects do
            byFullPath.[project.FullPath] <- project

        let visited = HashSet<string>(StringComparer.Ordinal)
        let active = HashSet<string>(StringComparer.Ordinal)
        let ordered = ResizeArray<ProjectPlan>()

        let rec visit (project: ProjectPlan) =
            if visited.Add project.FullPath then
                if active.Add project.FullPath then
                    for _, referenceProject, _ in project.References do
                        match referenceProject with
                        | Some path ->
                            match byFullPath.TryGetValue path with
                            | true, referenced -> visit referenced
                            | _ -> ()
                        | None -> ()

                    active.Remove project.FullPath |> ignore
                    ordered.Add project

        for project in projects do
            visit project

        List.ofSeq ordered

    type private AnalyzerLoadContext(directory: string) =
        inherit AssemblyLoadContext("ghcp-analyzers:" + directory, false)

        override _.Load(name: AssemblyName) : Assembly =
            if String.Equals(name.Name, "Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
               || String.Equals(name.Name, "Microsoft.CodeAnalysis.CSharp", StringComparison.OrdinalIgnoreCase)
               || String.Equals(name.Name, "System.Collections.Immutable", StringComparison.OrdinalIgnoreCase) then
                null
            else
                let candidate = Path.Combine(directory, name.Name + ".dll")

                if File.Exists candidate then
                    base.LoadFromAssemblyPath candidate
                else
                    null

    let loadAnalyzerDirectory (directory: string) (assemblyPath: string) : Assembly * Type list =
        try
            if File.Exists assemblyPath then
                let context = AnalyzerLoadContext(directory)
                let assembly = context.LoadFromAssemblyPath(Path.GetFullPath assemblyPath)

                let types =
                    try
                        assembly.GetTypes()
                    with :? ReflectionTypeLoadException as ex ->
                        ex.Types |> Array.filter (fun item -> not (isNull item))

                assembly, List.ofArray types
            else
                null, []
        with _ ->
            null, []

    let private generatorCache = Dictionary<string, ISourceGenerator list>(StringComparer.Ordinal)
    let private suppressorCache = Dictionary<string, DiagnosticSuppressor list>(StringComparer.Ordinal)
    let private metadataReferenceCache = Dictionary<string, MetadataReference>(StringComparer.Ordinal)
    let private compilationCache = Dictionary<string, CSharpCompilation * ImmutableArray<Diagnostic>>(StringComparer.Ordinal)

    let private loadGenerators (analyzerPaths: string list) : ISourceGenerator list =
        let result = ResizeArray<ISourceGenerator>()
        let directories =
            analyzerPaths
            |> List.map Path.GetDirectoryName
            |> List.distinct

        for directory in directories do
            let assemblies =
                analyzerPaths
                |> List.filter (fun path -> String.Equals(Path.GetDirectoryName path, directory, StringComparison.Ordinal))

            for assemblyPath in assemblies do
                match generatorCache.TryGetValue assemblyPath with
                | true, cached ->
                    for generator in cached do
                        result.Add generator
                | _ ->
                    let loaded = ResizeArray<ISourceGenerator>()

                    try
                        let _, types = loadAnalyzerDirectory directory assemblyPath

                        for candidate in types do
                            if not candidate.IsAbstract && not candidate.IsInterface then
                                try
                                    if typeof<IIncrementalGenerator>.IsAssignableFrom candidate then
                                        let instance = Activator.CreateInstance(candidate) :?> IIncrementalGenerator
                                        loaded.Add(instance.AsSourceGenerator())
                                    elif typeof<ISourceGenerator>.IsAssignableFrom candidate then
                                        let instance = Activator.CreateInstance(candidate) :?> ISourceGenerator
                                        loaded.Add instance
                                with _ ->
                                    ()
                    with _ ->
                        ()

                    generatorCache.[assemblyPath] <- List.ofSeq loaded

                    for generator in loaded do
                        result.Add generator

        List.ofSeq result

    let private loadSuppressors (analyzerPaths: string list) : DiagnosticSuppressor list =
        let result = ResizeArray<DiagnosticSuppressor>()
        let directories =
            analyzerPaths
            |> List.map Path.GetDirectoryName
            |> List.distinct

        for directory in directories do
            let assemblies =
                analyzerPaths
                |> List.filter (fun path -> String.Equals(Path.GetDirectoryName path, directory, StringComparison.Ordinal))

            for assemblyPath in assemblies do
                match suppressorCache.TryGetValue assemblyPath with
                | true, cached ->
                    for suppressor in cached do
                        result.Add suppressor
                | _ ->
                    let loaded = ResizeArray<DiagnosticSuppressor>()

                    try
                        let _, types = loadAnalyzerDirectory directory assemblyPath

                        for candidate in types do
                            if not candidate.IsAbstract && not candidate.IsInterface then
                                try
                                    if typeof<DiagnosticSuppressor>.IsAssignableFrom candidate then
                                        let instance = Activator.CreateInstance(candidate) :?> DiagnosticSuppressor
                                        loaded.Add instance
                                with _ ->
                                    ()
                    with _ ->
                        ()

                    suppressorCache.[assemblyPath] <- List.ofSeq loaded

                    for suppressor in loaded do
                        result.Add suppressor

        List.ofSeq result

    let private metadataReference (referencePath: string) : Result<MetadataReference, string> =
        let fullPath = Path.GetFullPath referencePath

        match metadataReferenceCache.TryGetValue fullPath with
        | true, reference -> Ok reference
        | _ ->
            try
                let reference = MetadataReference.CreateFromFile fullPath
                metadataReferenceCache.[fullPath] <- reference
                Ok reference
            with ex ->
                Error ex.Message

    let private diagnosticPath
        (project: ProjectPlan)
        (pathMap: Dictionary<string, string>)
        (diagnostic: Diagnostic)
        : string * int =
        let span = diagnostic.Location.GetLineSpan()
        let path = span.Path

        let mapped =
            if String.IsNullOrEmpty path then
                project.RelativePath
            elif pathMap.ContainsKey path then
                pathMap.[path]
            elif Path.IsPathRooted path then
                match pathMap.TryGetValue(Path.GetFullPath path) with
                | true, relative -> relative
                | _ -> project.RelativePath
            else
                project.RelativePath

        let line =
            if span.StartLinePosition.Line >= 0 then
                span.StartLinePosition.Line + 1
            else
                0

        mapped, line

    let buildCompilations
        (plan: ScanPlan)
        (overrides: FixtureOverride list)
        (includeDiagnostics: bool)
        : CompilationSet =
        let findings = ResizeArray<RuleFinding>()
        let ordered = orderProjects plan.Projects
        let cacheKeyPrefix =
            if plan.FixtureMode then
                ""
            else
                String.Join("\n", ordered |> List.map (fun project -> project.FullPath)) + "\n"

        let compiled = Dictionary<string, CSharpCompilation>(StringComparer.Ordinal)
        let results = ResizeArray<ProjectPlan * CSharpCompilation * ImmutableArray<Diagnostic>>()

        let pathMap = Dictionary<string, string>(StringComparer.Ordinal)

        for file in plan.Files do
            pathMap.[Path.GetFullPath file.FullPath] <- file.RelativePath

        let overrideByProject =
            overrides
            |> List.groupBy (fun item -> item.ProjectRelativePath)
            |> List.map (fun (project, items) -> project, items)
            |> Map.ofList

        let emitDiagnostics (project: ProjectPlan) (diagnostics: ImmutableArray<Diagnostic>) =
            if includeDiagnostics then
                let treatWarningsAsErrors, warningsAsErrors, noWarn = diagnosticsConfiguration project
                let warningIds = HashSet<string>(warningsAsErrors, StringComparer.OrdinalIgnoreCase)
                let suppressed = HashSet<string>(noWarn, StringComparer.OrdinalIgnoreCase)

                let report (diagnostic: Diagnostic) =
                    let id = diagnostic.Id
                    let isSuppressed = suppressed.Contains id

                    let severity =
                        if diagnostic.IsSuppressed || isSuppressed then
                            DiagnosticSeverity.Hidden
                        elif diagnostic.Severity = DiagnosticSeverity.Error then
                            DiagnosticSeverity.Error
                        elif diagnostic.Severity = DiagnosticSeverity.Warning && (warningIds.Contains id || treatWarningsAsErrors) then
                            DiagnosticSeverity.Error
                        else
                            diagnostic.Severity

                    if severity = DiagnosticSeverity.Error then
                        let path, line = diagnosticPath project pathMap diagnostic

                        findings.Add
                            { Rule = "SCAN.compilation-error"
                              Path = path
                              Line = line
                              Message = sprintf "%s: %s" id (diagnostic.GetMessage()) }

                for diagnostic in diagnostics do
                    report diagnostic

        for project in ordered do
            let parseOptions = parseOptions project
            let overridesForProject = overrideByProject.TryFind project.RelativePath |> Option.defaultValue []
            let cacheKey = cacheKeyPrefix + project.FullPath

            let cached =
                if plan.FixtureMode || not overridesForProject.IsEmpty then
                    None
                else
                    match compilationCache.TryGetValue cacheKey with
                    | true, value -> Some value
                    | _ -> None

            match cached with
            | Some(finalCompilation, effectiveDiagnostics) ->
                compiled.[project.FullPath] <- finalCompilation
                results.Add(project, finalCompilation, effectiveDiagnostics)
                emitDiagnostics project effectiveDiagnostics
            | None ->
                let analyzerConfigs = List<AnalyzerConfig>()

                for editorConfigPath in project.EditorConfigFiles do
                    if File.Exists editorConfigPath then
                        try
                            analyzerConfigs.Add(AnalyzerConfig.Parse(File.ReadAllText editorConfigPath, editorConfigPath))
                        with _ ->
                            ()

                let configSet =
                    if analyzerConfigs.Count > 0 then
                        Some(AnalyzerConfigSet.Create(analyzerConfigs))
                    else
                        None

                let optionsProvider = OptionsProvider(configSet)

                let replacedRelativePaths =
                    overridesForProject
                    |> List.map (fun item -> item.RelativePath)
                    |> Set.ofList

                let trees = ResizeArray<SyntaxTree>()
                let seenTreePaths = HashSet<string>(StringComparer.Ordinal)

                for compileFullPath, compileRelativePath, generated in project.CompileFiles do
                    let includeTree =
                        if plan.FixtureMode then
                            generated
                        else
                            not (replacedRelativePaths.Contains compileRelativePath)

                    if includeTree then
                        if File.Exists compileFullPath && not (seenTreePaths.Contains compileFullPath) then
                            let text = File.ReadAllText compileFullPath
                            let tree = CSharpSyntaxTree.ParseText(text, parseOptions, compileFullPath)
                            trees.Add tree
                            seenTreePaths.Add compileFullPath |> ignore

                for item in overridesForProject do
                    let tree = CSharpSyntaxTree.ParseText(item.Text, parseOptions, item.FullPath)
                    trees.Add tree
                    seenTreePaths.Add item.FullPath |> ignore
                    pathMap.[Path.GetFullPath item.FullPath] <- item.RelativePath

                let references = ResizeArray<MetadataReference>()

                for referencePath, projectPath, _ in project.References do
                    match projectPath with
                    | Some sourceProject ->
                        match compiled.TryGetValue sourceProject with
                        | true, dependency -> references.Add(dependency.ToMetadataReference())
                        | _ ->
                            findings.Add
                                { Rule = "SCAN.host"
                                  Path = project.RelativePath
                                  Line = 0
                                  Message =
                                    sprintf "project reference '%s' has no scanned compilation" sourceProject }
                    | None ->
                        if File.Exists referencePath then
                            match metadataReference referencePath with
                            | Ok reference -> references.Add reference
                            | Error message ->
                                findings.Add
                                    { Rule = "SCAN.host"
                                      Path = project.RelativePath
                                      Line = 0
                                      Message = sprintf "metadata reference '%s' failed to load: %s" referencePath message }
                        else
                            findings.Add
                                { Rule = "SCAN.host"
                                  Path = project.RelativePath
                                  Line = 0
                                  Message = sprintf "metadata reference '%s' does not exist" referencePath }

                let compilation =
                    CSharpCompilation.Create(
                        Path.GetFileNameWithoutExtension project.FullPath,
                        trees,
                        references,
                        compileOptions project
                    )

                let generators =
                    if plan.FixtureMode && overridesForProject.IsEmpty then
                        []
                    else
                        loadGenerators project.Analyzers

                let finalCompilation, generatorDiagnostics =
                    if generators.IsEmpty then
                        compilation, ImmutableArray<Diagnostic>.Empty
                    else
                        try
                            let driver =
                                CSharpGeneratorDriver.Create(
                                    generators,
                                    Seq.empty,
                                    parseOptions,
                                    optionsProvider
                                )

                            let mutable updated : Compilation = compilation
                            let mutable diagnostics : ImmutableArray<Diagnostic> = ImmutableArray<Diagnostic>.Empty
                            let driverResult = driver.RunGeneratorsAndUpdateCompilation(compilation, &updated, &diagnostics)
                            ignore driverResult
                            updated :?> CSharpCompilation, diagnostics
                        with ex ->
                            findings.Add
                                { Rule = "SCAN.host"
                                  Path = project.RelativePath
                                  Line = 0
                                  Message = sprintf "generator driver failed: %s" ex.Message }
                            compilation, ImmutableArray<Diagnostic>.Empty

                let needEffectiveDiagnostics = includeDiagnostics || not plan.FixtureMode

                let suppressors =
                    if needEffectiveDiagnostics && not (project.Analyzers.IsEmpty) then
                        loadSuppressors project.Analyzers
                    else
                        []

                let compilationDiagnostics =
                    if suppressors.IsEmpty then
                        finalCompilation.GetDiagnostics()
                    else
                        try
                            let analyzers = suppressors |> Seq.cast<DiagnosticAnalyzer> |> ImmutableArray.CreateRange

                            let analyzerOptions =
                                AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, optionsProvider)

                            let withAnalyzers =
                                CompilationWithAnalyzers(finalCompilation, analyzers, analyzerOptions)

                            withAnalyzers.GetAllDiagnosticsAsync().GetAwaiter().GetResult()
                        with ex ->
                            findings.Add
                                { Rule = "SCAN.host"
                                  Path = project.RelativePath
                                  Line = 0
                                  Message = sprintf "diagnostic suppressor failed: %s" ex.Message }
                            finalCompilation.GetDiagnostics()

                let effectiveDiagnostics =
                    if generatorDiagnostics.IsEmpty then
                        compilationDiagnostics
                    else
                        let combined = ImmutableArray.CreateBuilder<Diagnostic>()
                        combined.AddRange(compilationDiagnostics)
                        combined.AddRange(generatorDiagnostics)
                        combined.ToImmutable()

                compiled.[project.FullPath] <- finalCompilation
                results.Add(project, finalCompilation, effectiveDiagnostics)

                if not plan.FixtureMode && overridesForProject.IsEmpty then
                    compilationCache.[cacheKey] <- (finalCompilation, effectiveDiagnostics)

                emitDiagnostics project effectiveDiagnostics

        let sources = ResizeArray<ScanSource>()

        for project, compilation, _ in results do
            for tree in compilation.SyntaxTrees do
                let normalized = Path.GetFullPath tree.FilePath

                match plan.Files |> List.tryFind (fun file -> String.Equals(Path.GetFullPath file.FullPath, normalized, StringComparison.Ordinal)) with
                | Some file ->
                    let model = compilation.GetSemanticModel(tree, true)

                    sources.Add
                        { File = file
                          Tree = tree
                          Compilation = compilation
                          SemanticModel = model }
                | None -> ()

        { Projects = List.ofSeq results
          Sources = List.ofSeq sources
          Findings = List.ofSeq findings }

    let symbolFullName (symbol: ISymbol) : string =
        symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)

    let containingTypeName (symbol: ISymbol) : string =
        if isNull symbol.ContainingType then
            ""
        else
            symbol.ContainingType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)

    let typeDisplayName (symbolType: ITypeSymbol) : string =
        if isNull symbolType then
            ""
        else
            symbolType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)
