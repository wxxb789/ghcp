namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Collections.Immutable
open System.IO
open System.Runtime.CompilerServices
open System.Text.Json
open System.Threading.Tasks
open System.Xml
open System.Xml.Linq
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax
open Microsoft.CodeAnalysis.Diagnostics
open Microsoft.CodeAnalysis.Operations
open Microsoft.CodeAnalysis.Text

module BannedRules =

    [<Literal>]
    let private Rs0030 = "RS0030"

    let private testMember = "Ghcp.CodecTests.Platform.WinRtAbiTests.ReadInterop"
    let private suppressMessage = "System.Diagnostics.CodeAnalysis.SuppressMessageAttribute"
    let private unconditionalSuppressMessage = "System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute"
    let private warningProperties = [ "NoWarn"; "WarningsNotAsErrors" ]

    /// Cross-cell state: a manifest entry is satisfied by any cell and the per-test suppression cap
    /// counts distinct locations across the matrix, so both accumulate until the last cell.
    type SymbolFacts =
        { Resolved: HashSet<string>
          TestSuppressions: Dictionary<string * int, int>
          Manifests: (string * (int * string) list option) list }

    let private equalIgnoreCase (expected: string) (actual: string) =
        String.Equals(expected, actual, StringComparison.OrdinalIgnoreCase)

    let private add (findings: ResizeArray<RuleFinding>) rule path line message =
        findings.Add { Rule = rule; Path = path; Line = line; Message = message }

    let private suppression findings = add findings "BANNED.suppression"

    let private constantString (operation: IOperation) =
        let constant = operation.ConstantValue
        if constant.HasValue then
            match constant.Value with
            | :? string as value -> Some value
            | _ -> None
        else
            None

    let private isRs0030CheckId (value: string) =
        if equalIgnoreCase Rs0030 value then
            true
        elif value.Length <= Rs0030.Length then
            false
        else
            // CheckId is an identifier optionally followed immediately by a colon and arbitrary title.
            // Use Roslyn tokens, checking original spelling and adjacency; only the prefix is parsed.
            use tokens = SyntaxFactory.ParseTokens(value).GetEnumerator()
            tokens.MoveNext()
            && tokens.Current.SpanStart = 0
            && equalIgnoreCase Rs0030 tokens.Current.Text
            && tokens.MoveNext()
            && tokens.Current.SpanStart = Rs0030.Length
            && (tokens.Current.IsKind(SyntaxKind.ColonToken) || tokens.Current.IsKind(SyntaxKind.ColonColonToken))

    let private suppressionAttribute (model: SemanticModel) (attribute: AttributeSyntax) =
        match model.GetOperation(attribute) with
        | :? IAttributeOperation as operation ->
            match operation.Operation with
            | :? IObjectCreationOperation as creation when not (isNull creation.Constructor) ->
                let declaringType = creation.Constructor.ContainingType.ToDisplayString()
                if declaringType <> suppressMessage && declaringType <> unconditionalSuppressMessage then
                    None
                else
                    let argument ordinal =
                        creation.Arguments
                        |> Seq.tryPick (fun arg ->
                            if not (isNull arg.Parameter) && arg.Parameter.Ordinal = ordinal then constantString arg.Value
                            else None)

                    match argument 1 with
                    | Some checkId when isRs0030CheckId checkId ->
                        let justification =
                            attribute.ArgumentList.Arguments
                            |> Seq.tryPick (fun arg ->
                                if not (isNull arg.NameEquals) && arg.NameEquals.Name.Identifier.ValueText = "Justification" then
                                    match model.GetOperation(arg.Expression) with
                                    | null -> None
                                    | value -> constantString value
                                else None)

                        Some(declaringType = suppressMessage && argument 0 = Some "ApiDesign" && checkId = Rs0030,
                             justification |> Option.exists (String.IsNullOrWhiteSpace >> not))
                    | _ -> None
            | _ -> None
        | _ -> None

    let private hasTestWaiver (plan: ScanPlan) =
        let path = Path.Combine(plan.ScanRoot, ".harness", "scrape-waivers.json")
        if not (File.Exists path) then
            false
        else
            use document = JsonDocument.Parse(File.ReadAllText path)
            match JsonRead.tryProperty "waivers" document.RootElement with
            | Some waivers when waivers.ValueKind = JsonValueKind.Array ->
                waivers.EnumerateArray()
                |> Seq.exists (fun entry ->
                    JsonRead.stringProperty "channel" entry = Some "rs0030"
                    && JsonRead.stringProperty "kind" entry = Some "temporary"
                    && JsonRead.stringProperty "member" entry = Some testMember)
            | _ -> false

    let private isWaivedDeclaration (model: SemanticModel) (attribute: AttributeSyntax) =
        match attribute.Parent.Parent with
        | :? MethodDeclarationSyntax as method ->
            let symbol = model.GetDeclaredSymbol(method)
            not (isNull symbol)
            && (symbol.ContainingType.ToDisplayString() + "." + symbol.Name) = testMember
            && symbol.IsStatic
            && symbol.Arity = 0
            && symbol.Parameters.Length = 1
            && symbol.Parameters[0].Type.SpecialType = SpecialType.System_String
            && symbol.Parameters[0].RefKind = RefKind.None
        | _ -> false

    let private checkSourceSuppressions (set: CompilationSet) (plan: ScanPlan) (facts: SymbolFacts) findings =
        let waived = hasTestWaiver plan
        let testSuppressions = facts.TestSuppressions
        let waivedMethods = HashSet<SyntaxTree * int>()

        let exceedsTestCap path spanStart =
            let location = path, spanStart
            match testSuppressions.TryGetValue location with
            | true, ordinal -> ordinal > 1
            | false, _ ->
                let ordinal = testSuppressions.Count + 1
                testSuppressions.Add(location, ordinal)
                ordinal > 1

        for source in set.Sources do
            let model = source.SemanticModel
            let path = source.File.RelativePath
            let root = source.Tree.GetRoot()

            for trivia in root.DescendantTrivia(descendIntoTrivia = true) do
                match trivia.GetStructure() with
                | :? PragmaWarningDirectiveTriviaSyntax as directive when directive.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword) ->
                    let disables =
                        directive.ErrorCodes.Count = 0
                        || (directive.ErrorCodes |> Seq.exists (fun code ->
                            match code with
                            | :? IdentifierNameSyntax as identifier -> equalIgnoreCase Rs0030 identifier.Identifier.ValueText
                            | _ -> false))
                    if disables then
                        suppression findings path (RuleLocation.lineOfNode directive) "#pragma warning disables RS0030"
                | _ -> ()

            for node in root.DescendantNodes() do
                match node with
                | :? AttributeSyntax as attribute ->
                    match suppressionAttribute model attribute with
                    | Some (canonical, justified) ->
                        let line = RuleLocation.lineOfNode attribute
                        let target = (attribute.Parent :?> AttributeListSyntax).Target
                        if not (isNull target) && (target.Identifier.ValueText = "assembly" || target.Identifier.ValueText = "module") then
                            suppression findings path line "assembly- or module-level RS0030 suppression is banned"
                        else
                            let why =
                                if source.File.Area <> "tests" then Some "RS0030 member suppressions are forbidden outside tests"
                                elif exceedsTestCap path attribute.SpanStart then Some "at most one RS0030 member suppression is allowed in tests"
                                elif not justified then Some "member-level RS0030 suppression needs a non-blank Justification"
                                elif not canonical then Some "only the approved SuppressMessage(\"ApiDesign\", \"RS0030\") form can be waived"
                                elif not (isNull target) && target.Identifier.ValueText <> "method" then
                                    Some "only a method-level RS0030 suppression can be waived"
                                elif not waived || path <> "tests/Ghcp.CodecTests/Platform/WinRtAbiTests.cs" || not (isWaivedDeclaration model attribute) then
                                    Some ("no approved temporary RS0030 waiver matches this declaration; only " + testMember + " is eligible")
                                else None

                            match why with
                            | Some reason -> add findings "BANNED.justification" path line reason
                            | None -> waivedMethods.Add((source.Tree, attribute.Parent.Parent.SpanStart)) |> ignore
                    | _ -> ()
                | _ -> ()
        waivedMethods

    let private checkRegexTypeReferences (set: CompilationSet) (waivedMethods: HashSet<SyntaxTree * int>) findings =
        // BannedApiAnalyzers enforces the type at calls and constructions, but not all type syntax
        // (e.g. a field declaration or the target of a using alias). Include those bound references.
        let candidates = Dictionary<CSharpCompilation, HashSet<string>>()
        let typeNames (compilation: CSharpCompilation) =
            match candidates.TryGetValue compilation with
            | true, value -> value
            | false, _ ->
                let names = HashSet<string>(StringComparer.Ordinal)
                names.Add "Regex" |> ignore
                // Global aliases can come from SDK-generated trees rather than the handwritten tree.
                for tree in compilation.SyntaxTrees do
                    let scope (node: SyntaxNode) = node :? CompilationUnitSyntax || node :? BaseNamespaceDeclarationSyntax
                    for node in tree.GetRoot().DescendantNodes(scope) do
                        match node with
                        | :? UsingDirectiveSyntax as directive when not (isNull directive.Alias) ->
                            names.Add(directive.Alias.Name.Identifier.ValueText) |> ignore
                        | _ -> ()
                candidates.Add(compilation, names)
                names

        for source in set.Sources do
            let regex = source.Compilation.GetTypeByMetadataName("System.Text.RegularExpressions.Regex")
            if not (isNull regex) then
                let names = typeNames source.Compilation
                for node in source.Tree.GetRoot().DescendantNodes() do
                    match node with
                    | :? IdentifierNameSyntax as name when names.Contains name.Identifier.ValueText
                                                           && SymbolEqualityComparer.Default.Equals(source.SemanticModel.GetSymbolInfo(name).Symbol, regex) ->
                        let waived = name.Ancestors() |> Seq.exists (fun parent ->
                            parent.IsKind SyntaxKind.MethodDeclaration && waivedMethods.Contains((source.Tree, parent.SpanStart)))
                        if not waived then
                            add findings Rs0030 source.File.RelativePath (RuleLocation.lineOfNode name) "System.Text.RegularExpressions.Regex is banned"
                    | _ -> ()

    let private fixtureFiles scanRoot =
        let rec enumerate directory prefix =
            seq {
                for path in Directory.EnumerateFiles directory do
                    yield path, prefix + Path.GetFileName path
                for child in Directory.EnumerateDirectories directory do
                    yield! enumerate child (prefix + Path.GetFileName child + "/")
            }
        enumerate scanRoot ""

    let private generatedExclusion = "dotnet_banned_api_analyzer.exclude_generated_code"
    let private bannedConfigName = "Ghcp.BannedApi.editorconfig"
    let private bannedConfigTemplate = ".harness/BannedApi.editorconfig"

    let private approvedGeneratorOutputs =
        [ "Microsoft.Extensions.Logging.Generators", "Microsoft.Extensions.Logging.Generators.LoggerMessageGenerator", "LoggerMessage.g.cs"
          "Microsoft.AspNetCore.Http.RequestDelegateGenerator", "Microsoft.AspNetCore.Http.RequestDelegateGenerator.RequestDelegateGenerator", "GeneratedRouteBuilderExtensions.g.cs" ]

    let private excludesGeneratedCode (options: AnalyzerConfigOptionsResult) =
        match options.AnalyzerOptions.TryGetValue generatedExclusion with
        | true, value -> Boolean.TryParse value = (true, true)
        | false, _ -> false

    let private configSuppresses (options: AnalyzerConfigOptionsResult) =
        let broadSetting key =
            match options.AnalyzerOptions.TryGetValue key with
            | true, value ->
                [ "none"; "silent"; "suggestion"; "warning"; "default" ]
                |> List.exists (fun severity -> equalIgnoreCase severity value)
            | false, _ -> false

        excludesGeneratedCode options
        || (options.TreeOptions.Keys |> Seq.exists (equalIgnoreCase Rs0030))
        || broadSetting "dotnet_analyzer_diagnostic.category-apidesign.severity"
        || broadSetting "dotnet_analyzer_diagnostic.severity"

    let private generatorPaths root =
        approvedGeneratorOutputs |> List.map (fun (assembly, generator, file) -> Path.Combine(root, assembly, generator, file))

    let private approvedConfigLines =
        approvedGeneratorOutputs
        |> List.map (fun (assembly, generator, file) ->
            "[/" + assembly + "/" + generator + "/" + file + "]\n" + generatedExclusion + " = true")
        |> fun sections -> SourceText.From(String.Join("\n\n", sections) + "\n").Lines
        |> Seq.map (fun line -> line.ToString())
        |> Seq.toList

    let private isApprovedConfig path (contents: string) =
        // Roslyn's section list is internal. Require the closed template as exact lines (either line ending),
        // then verify with Roslyn that the two selectors apply to their intended paths and are not global.
        let lines = SourceText.From(contents).Lines |> Seq.map (fun line -> line.ToString()) |> Seq.toList
        if lines <> approvedConfigLines then false
        else
            let options = AnalyzerConfigSet.Create([ AnalyzerConfig.Parse(contents, path) ])
            not (configSuppresses options.GlobalConfigOptions)
            && (generatorPaths (Path.GetDirectoryName(path: string))
                |> List.forall (options.GetOptionsForSourcePath >> excludesGeneratedCode))

    let private checkEditorConfigs (set: CompilationSet) (plan: ScanPlan) (fixtureInputs: (string * string) list) findings =
        let inspect paths configPath (contents: string) relative =
            let config = AnalyzerConfig.Parse(contents, configPath)
            let configs = AnalyzerConfigSet.Create([ config ])
            if configSuppresses configs.GlobalConfigOptions
               || (paths |> Seq.exists (fun path -> configSuppresses (configs.GetOptionsForSourcePath path))) then
                suppression findings relative 0 "an analyzer config changes RS0030 enforcement"

        if plan.FixtureMode then
            let sourcePaths =
                seq {
                    for file in plan.Files do
                        if file.Kind = "cs" then yield file.FullPath
                    // Config-only fixtures apply selectors to the same paths as real Compile items.
                    for project in plan.Projects do
                        for _, relative, generated in project.CompileFiles do
                            if not generated then yield Path.Combine(plan.ScanRoot, relative)
                }
            for path, relative in fixtureInputs do
                let name = Path.GetFileName path
                if equalIgnoreCase ".editorconfig" name || equalIgnoreCase ".globalconfig" name || equalIgnoreCase ".globalconfig" (Path.GetExtension path) then
                    inspect sourcePaths path (File.ReadAllText path) relative
        else
            let disk = Dictionary<string, string option>(ProjectCompilation.pathComparer)
            let readFile path =
                match disk.TryGetValue path with
                | true, value -> value
                | false, _ ->
                    let value = if File.Exists path then Some(File.ReadAllText path) else None
                    disk.Add(path, value)
                    value
            let template = Path.Combine(plan.ScanRoot, ".harness", "BannedApi.editorconfig")
            match readFile template with
            | Some contents when isApprovedConfig template contents -> ()
            | _ -> suppression findings bannedConfigTemplate 0 "template must contain only the exact SDK generator exemptions"
            let samePath (left: string) (right: string) = ProjectCompilation.pathComparer.Equals(left, right)
            let validated = Dictionary<string * string, bool>()
            let approvedFinal path contents =
                let key = path, contents
                match validated.TryGetValue key with
                | true, result -> result
                | false, _ ->
                    let result = isApprovedConfig path contents
                    validated.Add(key, result)
                    result
            let sourcePathsByConfig = Dictionary<string * string, HashSet<string>>()
            for project, compilation, _ in set.Projects do
                let paths = [ for tree in compilation.SyntaxTrees -> tree.FilePath ]
                let value name = project.Properties.[name].GetString() |> Path.TrimEndingDirectorySeparator
                let intermediate = value "GhcpCompilerIntermediateDirectory"
                let compilerOutput = value "GhcpCompilerOutputDirectory"
                let emitted = value "GhcpCompilerGeneratedDirectory"
                let generatorRoot = if emitted = "" then compilerOutput else emitted
                let exemptPaths = generatorPaths generatorRoot
                let expected = Path.Combine(generatorRoot, bannedConfigName)
                let report message =
                    suppression findings project.RelativePath 0 (sprintf "%s (%s/%s)" message project.Configuration project.Rid)
                if intermediate = "" || not (samePath intermediate compilerOutput)
                   || (emitted <> "" && not (samePath emitted (Path.Combine(intermediate, "generated")))) then
                    report "SDK generator exemptions are not rooted in the compiler intermediate output"
                if project.CompileFiles |> List.exists (fun (path, _, _) -> exemptPaths |> List.exists (samePath path)) then
                    report "an explicit Compile input matches an exempt SDK generator path"
                match project.EditorConfigFiles |> List.filter (samePath expected) with
                | [ path ] ->
                    match ProjectCompilation.readInput project readFile path with
                    | Some contents when approvedFinal path contents -> ()
                    | _ -> report "final compiler analyzer config must contain only the exact SDK generator exemptions"
                | _ -> report "expected exactly one SDK generator analyzer config in the compiler output tree"
                for configPath in project.EditorConfigFiles do
                    if not (samePath configPath expected) then
                        if samePath configPath template || equalIgnoreCase bannedConfigName (Path.GetFileName configPath) then
                            report "SDK generator exemption config is an unexpected compiler input"
                        match ProjectCompilation.readInput project readFile configPath with
                        | Some contents ->
                            let key = configPath, contents
                            match sourcePathsByConfig.TryGetValue key with
                            | true, existing -> existing.UnionWith paths
                            | false, _ -> sourcePathsByConfig.Add(key, HashSet(paths, ProjectCompilation.pathComparer))
                        | None -> () // ProjectCompilation reports the missing input.

            for KeyValue((path, contents), sourcePaths) in sourcePathsByConfig do
                inspect sourcePaths path contents (Path.GetRelativePath(plan.ScanRoot, path))

    let private checkCellSuppressions (set: CompilationSet) (plan: ScanPlan) (facts: SymbolFacts) findings =
        let waivedMethods = checkSourceSuppressions set plan facts findings
        let fixtureInputs = if plan.FixtureMode then List.ofSeq (fixtureFiles plan.ScanRoot) else []
        checkEditorConfigs set plan fixtureInputs findings
        waivedMethods

    /// Evaluated MSBuild inputs that are not tied to one compiled cell.
    let checkSuppressions (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        for project in plan.Projects do
            for property in warningProperties do
                match Map.tryFind property project.Properties with
                | Some value when value.ValueKind = JsonValueKind.String ->
                    if MsBuildList.items (ParsedText.ofJsonString value) |> List.exists (equalIgnoreCase Rs0030) then
                        suppression findings project.RelativePath 0
                            (sprintf "evaluated %s contains RS0030 (%s/%s)" property project.Configuration project.Rid)
                | _ -> ()

        for file in plan.Files do
            let path, relative = file.FullPath, file.RelativePath
            let extension = Path.GetExtension path
            if [ ".props"; ".targets"; ".proj"; ".csproj"; ".fsproj"; ".vbproj"; ".vcxproj" ]
               |> List.exists (fun candidate -> equalIgnoreCase candidate extension) then
                let document = XDocument.Load(path, LoadOptions.SetLineInfo)
                for element in document.Descendants() do
                    let name = element.Name.LocalName
                    if (warningProperties |> List.exists (fun property -> equalIgnoreCase property name))
                       && (MsBuildList.items (ParsedText.ofXmlValue element) |> List.exists (equalIgnoreCase Rs0030)) then
                        suppression findings relative ((element :> IXmlLineInfo).LineNumber) (sprintf "%s contains RS0030" name)
        List.ofSeq findings

    let private manifests = [ "BannedSymbols.txt"; "tests/BannedSymbols.txt" ]

    let private manifestLines (contents: string) =
        seq {
            for line in SourceText.From(contents).Lines do
                let value = line.ToString()
                if not (String.IsNullOrWhiteSpace value) then yield line.LineNumber + 1, value
        }

    let symbols (plan: ScanPlan) =
        let readManifest relative =
            let path = Path.Combine(plan.ScanRoot, relative)
            if File.Exists path then Some [ for line, entry in manifestLines (File.ReadAllText path) -> line, entry ] else None
        { Resolved = HashSet<string>(StringComparer.Ordinal)
          TestSuppressions = Dictionary<string * int, int>()
          Manifests = [ for relative in manifests -> relative, readManifest relative ] }

    let private resolveSymbols (set: CompilationSet) (facts: SymbolFacts) =
        let resolves entry =
            set.Projects
            |> List.exists (fun (_, compilation, _) ->
                not (DocumentationCommentId.GetSymbolsForDeclarationId(entry, compilation).IsDefaultOrEmpty))

        for _, entries in facts.Manifests do
            for _, entry in Option.defaultValue [] entries do
                if not (facts.Resolved.Contains entry) && resolves entry then
                    facts.Resolved.Add entry |> ignore

    /// The manifest findings, judged once the whole matrix has been scanned.
    let manifestFindings (facts: SymbolFacts) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        for relative, entries in facts.Manifests do
            let baseLines = Map.tryFind relative plan.BannedBaseLines
            match entries with
            | Some lines ->
                let head = HashSet<string>(StringComparer.Ordinal)
                for line, entry in lines do
                    if head.Add entry && not (facts.Resolved.Contains entry) then
                        add findings "BANNED.symbols" relative line ("BannedSymbols line does not resolve to a symbol: " + entry)

                if head.Count = 0 then
                    add findings "BANNED.symbols" relative 0 "BannedSymbols manifest is empty"
                else
                    for _, entry in manifestLines (defaultArg baseLines "") do
                        if not (head.Contains entry) then
                            add findings "BANNED.symbols" relative 0 ("BannedSymbols removed a line present at the base: " + entry)
            | None when not plan.FixtureMode || baseLines.IsSome ->
                add findings "BANNED.symbols" relative 0 "BannedSymbols manifest is missing"
            | None -> ()

        List.ofSeq findings

    let private isBannedAnalyzer path =
        let name = Path.GetFileName(path: string)
        equalIgnoreCase "Microsoft.CodeAnalysis.BannedApiAnalyzers.dll" name
        || equalIgnoreCase "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll" name

    let private checkProjectWiring (plan: ScanPlan) (project: ProjectPlan) (compilation: CSharpCompilation) findings =
        let option name =
            match Map.tryFind name project.Properties with
            | Some value when value.ValueKind = JsonValueKind.String -> value.GetString()
            | _ -> ""
        let report message =
            let rid = if project.Rid = "" then "no RID" else project.Rid
            suppression findings project.RelativePath 0 (sprintf "%s (%s/%s)" message project.Configuration rid)
        let runAnalyzers = option "RunAnalyzers"
        if equalIgnoreCase "true" (option "_SkipAnalyzers")
           || equalIgnoreCase "true" (option "SkipAnalyzers")
           || equalIgnoreCase "false" runAnalyzers
           || (runAnalyzers = "" && equalIgnoreCase "false" (option "RunAnalyzersDuringBuild")) then
            report "build analyzers are disabled"

        let testDirectory = Path.GetFullPath(Path.Combine(plan.RepoRoot, "tests"))
        let samePath (left: string) (right: string) =
            ProjectCompilation.pathComparer.Equals(Path.GetFullPath left, Path.GetFullPath right)
        let rec isTestProject directory =
            not (String.IsNullOrEmpty directory)
            && (samePath directory testDirectory || isTestProject (Path.GetDirectoryName(directory: string)))
        let relative = if isTestProject (Path.GetDirectoryName project.FullPath) then "tests/BannedSymbols.txt" else "BannedSymbols.txt"
        let expected = Path.GetFullPath(Path.Combine(plan.RepoRoot, relative))
        match project.AdditionalFiles |> List.filter (fun path -> equalIgnoreCase "BannedSymbols.txt" (Path.GetFileName(path: string))) with
        | [ path ] when samePath path expected -> ()
        | _ -> report (sprintf "expected exactly one BannedSymbols.txt AdditionalFiles item: %s" relative)

        let options = compilation.Options
        let resolvedRuleset = option "ResolvedCodeAnalysisRuleSet"
        let ruleset = if resolvedRuleset = "" then option "CodeAnalysisRuleSet" else resolvedRuleset
        let rulesetOptions =
            if String.IsNullOrEmpty ruleset then None
            else
                let path = Path.GetFullPath(ruleset, Path.GetDirectoryName project.FullPath)
                Some(RuleSet.LoadEffectiveRuleSetFromFile path)
        let allErrors = options.GeneralDiagnosticOption = ReportDiagnostic.Error
        let isError =
            match options.SpecificDiagnosticOptions.TryGetValue Rs0030 with
            | true, value -> value = ReportDiagnostic.Error
            | false, _ ->
                match rulesetOptions with
                | Some rules ->
                    match rules.SpecificDiagnosticOptions.TryGetValue Rs0030 with
                    | true, value -> value = ReportDiagnostic.Error || (value = ReportDiagnostic.Warn && allErrors)
                    | false, _ -> allErrors || rules.GeneralDiagnosticOption = ReportDiagnostic.Error
                | None -> allErrors
        if not isError || options.WarningLevel = 0 then
            report "RS0030 must be an error"

    let private loadBannedAnalyzers (paths: string list) =
        let readAnalyzers path =
            let reference = ProjectCompilation.analyzerReference path
            let errors = ResizeArray<string>()
            let onFailure = EventHandler<AnalyzerLoadFailureEventArgs>(fun _ error -> errors.Add error.Message)
            reference.AnalyzerLoadFailed.AddHandler onFailure
            try
                let analyzers = reference.GetAnalyzers(LanguageNames.CSharp)
                if errors.Count > 0 then
                    failwith (String.Join("; ", errors))
                analyzers
            finally
                reference.AnalyzerLoadFailed.RemoveHandler onFailure

        seq {
            for path in paths do
                for analyzer in readAnalyzers path do
                    if analyzer.SupportedDiagnostics |> Seq.exists (fun descriptor -> descriptor.Id = Rs0030) then
                        yield analyzer
        }
        |> ImmutableArray.CreateRange<DiagnosticAnalyzer>

    let private apiDiagnostics = ConditionalWeakTable<CSharpCompilation, Lazy<Task<ImmutableArray<Diagnostic>>>>()

    let private checkApi (set: CompilationSet) (plan: ScanPlan) findings =
        let sources = Dictionary<CSharpCompilation, Dictionary<SyntaxTree, FilePlan>>()
        let scanned = HashSet<CSharpCompilation>()
        let analyzers = Dictionary<string list, ImmutableArray<DiagnosticAnalyzer>>()
        let jobs = ResizeArray<_>()
        let reportFailure (project: ProjectPlan) (ex: exn) =
            add findings "SCAN.host" project.RelativePath 0 ("banned API analyzer failed: " + ex.Message)

        for source in set.Sources do
            let files =
                match sources.TryGetValue source.Compilation with
                | true, files -> files
                | false, _ ->
                    let files = Dictionary<SyntaxTree, FilePlan>()
                    sources.Add(source.Compilation, files)
                    files
            files[source.Tree] <- source.File

        for project, compilation, _ in set.Projects do
            let hasSources, files = sources.TryGetValue compilation
            if not plan.FixtureMode || hasSources then
                try
                    if not plan.FixtureMode then checkProjectWiring plan project compilation findings
                    let paths = List.filter isBannedAnalyzer project.Analyzers
                    let projectAnalyzers, cached =
                        match analyzers.TryGetValue paths with
                        | true, loaded -> loaded, true
                        | false, _ ->
                            let loaded = loadBannedAnalyzers paths
                            analyzers.Add(paths, loaded)
                            loaded, false
                    if projectAnalyzers.IsDefaultOrEmpty then
                        suppression findings project.RelativePath 0
                            (sprintf "no evaluated Analyzer reports RS0030 (%s/%s)" project.Configuration project.Rid)
                    elif scanned.Add compilation then
                        let diagnostics =
                            apiDiagnostics.GetValue(compilation, fun _ ->
                                // Keep loading on the caller thread and never share an analyzer instance between compilations.
                                let instances = if cached then loadBannedAnalyzers paths else projectAnalyzers
                                lazy (
                                    let options = AnalyzerOptions(set.AdditionalFiles[compilation])
                                    // Only original Compile inputs are reportable, so no LoggerMessage exemption is needed here.
                                    let withAnalyzers = CompilationWithAnalyzers(compilation, instances, options)
                                    withAnalyzers.GetAnalyzerDiagnosticsAsync()))
                        jobs.Add(async {
                            let! outcome =
                                task {
                                    try
                                        let! result = diagnostics.Value
                                        return Ok result
                                    with ex ->
                                        return Error ex
                                } |> Async.AwaitTask
                            return project, hasSources, files, outcome
                        })
                with ex -> reportFailure project ex

        let results =
            Async.Parallel(jobs, maxDegreeOfParallelism = min 4 Environment.ProcessorCount)
            |> Async.RunSynchronously

        for project, hasSources, files, outcome in results do
            match outcome with
            | Error ex -> reportFailure project ex
            | Ok diagnostics ->
                try
                    for diagnostic in diagnostics do
                        if diagnostic.Id = "AD0001" || diagnostic.Id = "AD0002" then
                            add findings "SCAN.host" project.RelativePath 0 (diagnostic.GetMessage())
                        elif hasSources && diagnostic.Id = Rs0030 && diagnostic.Location.IsInSource then
                            match files.TryGetValue diagnostic.Location.SourceTree with
                            | true, file ->
                                let line = diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1
                                add findings Rs0030 file.RelativePath line (diagnostic.GetMessage())
                            | false, _ -> ()
                with ex -> reportFailure project ex

    /// Checks one build cell and folds the manifest lines it resolved into `facts`.
    let runCell (set: CompilationSet) (plan: ScanPlan) (facts: SymbolFacts) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()
        let waivedMethods = checkCellSuppressions set plan facts findings
        resolveSymbols set facts
        if not plan.FixtureMode || plan.Guard = "banned-api" then
            checkApi set plan findings
            checkRegexTypeReferences set waivedMethods findings

        List.ofSeq findings
