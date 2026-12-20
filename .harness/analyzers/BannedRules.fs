namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Collections.Immutable
open System.IO
open System.Text.Json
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

    let private isLoggerFactoryName name = name = "Define" || name = "DefineScope"

    let private isLoggerFactoryReference (model: SemanticModel) (name: SimpleNameSyntax) =
        let isLoggerFactory (symbol: ISymbol) =
            match symbol with
            | :? IMethodSymbol as method ->
                method.IsStatic
                && isLoggerFactoryName method.Name
                && method.ContainingType.ToDisplayString() = "Microsoft.Extensions.Logging.LoggerMessage"
            | _ -> false

        let expression =
            match name.Parent with
            | :? MemberAccessExpressionSyntax as access when access.Name = name -> access :> ExpressionSyntax
            | _ -> name :> ExpressionSyntax

        match expression.Parent with
        | :? InvocationExpressionSyntax as call when call.Expression = expression ->
            match model.GetOperation(call) with
            | :? IInvocationOperation as invocation -> isLoggerFactory invocation.TargetMethod
            | _ -> false
        | _ ->
            isLoggerFactory (model.GetSymbolInfo(expression).Symbol)
            || (model.GetMemberGroup(expression) |> Seq.exists isLoggerFactory)

    let private checkSourceSuppressions (set: CompilationSet) (plan: ScanPlan) findings =
        let waived = hasTestWaiver plan
        let testSuppressions = Dictionary<string * int, int>()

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

                            why |> Option.iter (add findings "BANNED.justification" path line)
                    | _ -> ()
                // The pinned in-build analyzer cannot exempt generator output, which calls these factories.
                // These semantic checks run on original Compile trees only, even if marked generated.
                | :? SimpleNameSyntax as name when isLoggerFactoryName name.Identifier.ValueText && isLoggerFactoryReference model name ->
                    add findings Rs0030 path (RuleLocation.lineOfNode name)
                        "LoggerMessage delegate factories are banned in hand-written code; use a LoggerMessage partial method"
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

    let private configSuppresses (options: AnalyzerConfigOptionsResult) =
        let broadSetting key =
            match options.AnalyzerOptions.TryGetValue key with
            | true, value ->
                [ "none"; "silent"; "suggestion"; "warning"; "default" ]
                |> List.exists (fun severity -> equalIgnoreCase severity value)
            | false, _ -> false

        (options.TreeOptions.Keys |> Seq.exists (equalIgnoreCase Rs0030))
        || broadSetting "dotnet_analyzer_diagnostic.category-apidesign.severity"
        || broadSetting "dotnet_analyzer_diagnostic.severity"

    let private checkEditorConfigs (plan: ScanPlan) (fixtureInputs: (string * string) list) findings =
        let inspect paths configPath relative =
            let config = AnalyzerConfig.Parse(File.ReadAllText configPath, configPath)
            let configs = AnalyzerConfigSet.Create([ config ])
            if configSuppresses configs.GlobalConfigOptions
               || (paths |> Seq.exists (fun path -> configSuppresses (configs.GetOptionsForSourcePath path))) then
                suppression findings relative 0 "an analyzer config overrides RS0030 severity"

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
                    inspect sourcePaths path relative
        else
            let sourcePathsByConfig = Dictionary<string, ResizeArray<string>>()
            for project in plan.Projects do
                let paths = [ for full, _, _ in project.CompileFiles -> full ]
                for configPath in project.EditorConfigFiles do
                    match sourcePathsByConfig.TryGetValue configPath with
                    | true, existing -> existing.AddRange paths
                    | false, _ -> sourcePathsByConfig.Add(configPath, ResizeArray(paths))

            for KeyValue(path, sourcePaths) in sourcePathsByConfig do
                inspect sourcePaths path (Path.GetRelativePath(plan.ScanRoot, path))

    let private checkSuppressions (set: CompilationSet) (plan: ScanPlan) findings =
        checkSourceSuppressions set plan findings
        let fixtureInputs = if plan.FixtureMode then List.ofSeq (fixtureFiles plan.ScanRoot) else []
        checkEditorConfigs plan fixtureInputs findings

        for evaluation in plan.Evaluations do
            let project = JsonRead.stringOr "project" "" evaluation
            let configuration = JsonRead.stringOr "configuration" "" evaluation
            let rid = JsonRead.stringOr "rid" "" evaluation

            for property in warningProperties do
                match JsonRead.tryProperty property evaluation with
                | Some value when value.ValueKind = JsonValueKind.String ->
                    if MsBuildList.items (ParsedText.ofJsonString value) |> List.exists (equalIgnoreCase Rs0030) then
                        suppression findings project 0 (sprintf "evaluated %s contains RS0030 (%s/%s)" property configuration rid)
                | _ -> ()

        for path, relative in fixtureInputs do
            let extension = Path.GetExtension path
            if [ ".props"; ".targets"; ".csproj" ] |> List.exists (fun candidate -> equalIgnoreCase candidate extension) then
                let document = XDocument.Load(path, LoadOptions.SetLineInfo)
                for element in document.Descendants() do
                    let name = element.Name.LocalName
                    if (warningProperties |> List.exists (fun property -> equalIgnoreCase property name))
                       && (MsBuildList.items (ParsedText.ofXmlValue element) |> List.exists (equalIgnoreCase Rs0030)) then
                        suppression findings relative ((element :> IXmlLineInfo).LineNumber) (sprintf "%s contains RS0030" name)

    let private manifests = [ "BannedSymbols.txt"; "tests/BannedSymbols.txt" ]

    let private checkSymbols (set: CompilationSet) (plan: ScanPlan) findings =
        let manifestLines (contents: string) =
            seq {
                for line in SourceText.From(contents).Lines do
                    let value = line.ToString()
                    if not (String.IsNullOrWhiteSpace value) then yield line.LineNumber + 1, value
            }

        let resolves entry =
            set.Projects
            |> List.exists (fun (_, compilation, _) ->
                not (DocumentationCommentId.GetSymbolsForDeclarationId(entry, compilation).IsDefaultOrEmpty))

        for relative in manifests do
            let path = Path.Combine(plan.ScanRoot, relative)
            let baseLines = Map.tryFind relative plan.BannedBaseLines
            if File.Exists path then
                let head = HashSet<string>(StringComparer.Ordinal)
                for line, entry in manifestLines (File.ReadAllText path) do
                    if head.Add entry && not (resolves entry) then
                        add findings "BANNED.symbols" relative line ("BannedSymbols line does not resolve to a symbol: " + entry)

                if head.Count = 0 then
                    add findings "BANNED.symbols" relative 0 "BannedSymbols manifest is empty"
                else
                    for _, entry in manifestLines (defaultArg baseLines "") do
                        if not (head.Contains entry) then
                            add findings "BANNED.symbols" relative 0 ("BannedSymbols removed a line present at the base: " + entry)
            elif not plan.FixtureMode || baseLines.IsSome then
                add findings "BANNED.symbols" relative 0 "BannedSymbols manifest is missing"

    type private BannedText(path: string) =
        inherit AdditionalText()
        let text = SourceText.From(File.ReadAllText path)
        override _.Path = path
        override _.GetText(_cancellationToken: System.Threading.CancellationToken) : SourceText = text

    let private isBannedAnalyzer path =
        let name = Path.GetFileName(path: string)
        equalIgnoreCase "Microsoft.CodeAnalysis.BannedApiAnalyzers.dll" name
        || equalIgnoreCase "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll" name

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

    let private checkApi (set: CompilationSet) (plan: ScanPlan) findings =
        let sources = Dictionary<CSharpCompilation, Dictionary<SyntaxTree, FilePlan>>()
        let options = Dictionary<string, AnalyzerOptions>()
        let analyzers = Dictionary<string list, ImmutableArray<DiagnosticAnalyzer>>()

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
            match sources.TryGetValue compilation with
            | true, files ->
                try
                    let paths = List.filter isBannedAnalyzer project.Analyzers
                    let projectAnalyzers =
                        match analyzers.TryGetValue paths with
                        | true, cached -> cached
                        | false, _ ->
                            let loaded = loadBannedAnalyzers paths
                            if loaded.IsDefaultOrEmpty then
                                failwith "no restored analyzer reports RS0030"
                            analyzers.Add(paths, loaded)
                            loaded

                    let relative = if files.Values |> Seq.exists (fun file -> file.Area = "tests") then "tests/BannedSymbols.txt" else "BannedSymbols.txt"
                    let analyzerOptions =
                        match options.TryGetValue relative with
                        | true, cached -> cached
                        | false, _ ->
                            let path = Path.Combine(plan.RepoRoot, relative)
                            let value = AnalyzerOptions(ImmutableArray.Create<AdditionalText>(BannedText(path)))
                            options.Add(relative, value)
                            value

                    // Report only findings on the fixture sources, not the real project's other Compile items.
                    let withAnalyzers = CompilationWithAnalyzers(compilation, projectAnalyzers, analyzerOptions)
                    for diagnostic in withAnalyzers.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult() do
                        if diagnostic.Id = "AD0001" || diagnostic.Id = "AD0002" then
                            add findings "SCAN.host" project.RelativePath 0 (diagnostic.GetMessage())
                        elif diagnostic.Id = Rs0030 && diagnostic.Location.IsInSource then
                            match files.TryGetValue diagnostic.Location.SourceTree with
                            | true, file ->
                                let line = diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1
                                add findings Rs0030 file.RelativePath line (diagnostic.GetMessage())
                            | false, _ -> ()
                with ex ->
                    add findings "SCAN.host" project.RelativePath 0 ("banned API analyzer failed: " + ex.Message)
            | false, _ -> ()

    let run (set: CompilationSet) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()
        checkSuppressions set plan findings
        checkSymbols set plan findings
        if plan.FixtureMode && plan.Guard = "banned-api" then checkApi set plan findings

        findings |> Seq.distinct |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule, finding.Message) |> Seq.toList
