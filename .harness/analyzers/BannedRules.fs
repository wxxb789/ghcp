namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.Collections.Immutable
open System.IO
open System.Reflection
open System.Runtime.Loader
open System.Text.Json
open System.Xml.Linq
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax
open Microsoft.CodeAnalysis.Diagnostics
open Microsoft.CodeAnalysis.Text

module BannedRules =

    [<Literal>]
    let private Rs0030 = "RS0030"

    type private BannedText(path: string, text: string) =
        inherit AdditionalText()

        override _.Path = path

        override _.GetText(_cancellationToken: System.Threading.CancellationToken) : SourceText =
            SourceText.From text

    let private stringArgument (model: SemanticModel) (argument: AttributeArgumentSyntax) : string option =
        let constant = model.GetConstantValue(argument.Expression)

        if constant.HasValue then
            match constant.Value with
            | :? string as value -> Some value
            | _ -> None
        else
            None

    let private attributeSuppression (model: SemanticModel) (attribute: AttributeSyntax) : (string * string * string option * bool) option =
        let symbol = model.GetSymbolInfo(attribute).Symbol

        let constructorType =
            match symbol with
            | :? IMethodSymbol as method -> method.ContainingType
            | _ -> null

        if
            isNull constructorType
            || not (String.Equals(constructorType.Name, "SuppressMessageAttribute", StringComparison.Ordinal))
        then
            None
        else
            let mutable category = None
            let mutable checkId = None
            let mutable justification = None
            let mutable positional = 0

            if not (isNull attribute.ArgumentList) then
                for argument in attribute.ArgumentList.Arguments do
                    let name =
                        if not (isNull argument.NameEquals) then
                            Some argument.NameEquals.Name.Identifier.ValueText
                        else
                            None

                    let value = stringArgument model argument

                    match name with
                    | Some "Category" -> category <- value
                    | Some "CheckId" -> checkId <- value
                    | Some "Justification" -> justification <- value
                    | Some _ -> ()
                    | None ->
                        if positional = 0 then
                            category <- value
                        elif positional = 1 then
                            checkId <- value

                        positional <- positional + 1

            match category, checkId with
            | Some categoryValue, Some checkIdValue ->
                let hasJustification =
                    match justification with
                    | Some value -> value.Length > 0
                    | None -> false

                Some(categoryValue, checkIdValue, justification, hasJustification)
            | _ -> None

    let private typePath (symbolType: INamedTypeSymbol) : string =
        let rec build (current: INamedTypeSymbol) =
            if isNull current then
                ""
            elif not (isNull current.ContainingType) then
                build current.ContainingType + "." + current.Name
            else
                let ns =
                    if isNull current.ContainingNamespace then
                        ""
                    else
                        current.ContainingNamespace.ToDisplayString()

                if String.IsNullOrEmpty ns then
                    current.Name
                else
                    ns + "." + current.Name

        build symbolType

    let private memberName (symbol: ISymbol) : string =
        match symbol with
        | :? INamedTypeSymbol as named -> typePath named
        | _ when not (isNull symbol.ContainingType) -> typePath symbol.ContainingType + "." + symbol.Name
        | _ -> symbol.Name

    let private declaredTarget (model: SemanticModel) (node: SyntaxNode) : ISymbol =
        let declaration =
            node.Ancestors()
            |> Seq.tryFind (fun ancestor -> ancestor :? MemberDeclarationSyntax)

        match declaration with
        | Some ancestor -> model.GetDeclaredSymbol(ancestor)
        | None -> null

    let private readWaiverMembers (plan: ScanPlan) : HashSet<string> =
        let members = HashSet<string>(StringComparer.Ordinal)
        let path = Path.Combine(plan.ScanRoot, ".harness", "scrape-waivers.json")

        if File.Exists path then
            use document = JsonDocument.Parse(File.ReadAllText path)

            match JsonRead.tryProperty "waivers" document.RootElement with
            | Some (waivers) when waivers.ValueKind = JsonValueKind.Array ->
                for entry in waivers.EnumerateArray() do
                    match
                        JsonRead.stringProperty "channel" entry,
                        JsonRead.stringProperty "member" entry,
                        JsonRead.stringProperty "kind" entry
                    with
                    | Some channel, Some memberName, Some kind ->
                        if
                            String.Equals(channel, "rs0030", StringComparison.Ordinal)
                            && String.Equals(kind, "temporary", StringComparison.Ordinal)
                        then
                            members.Add memberName |> ignore
                    | _ -> ()
            | _ -> ()

        members

    let private checkSuppressions
        (set: CompilationSet)
        (plan: ScanPlan)
        (findings: ResizeArray<RuleFinding>)
        : unit =
        let waivers = readWaiverMembers plan

        for source in set.Sources do
            let model = source.SemanticModel
            let path = source.File.RelativePath

            for trivia in source.Tree.GetRoot().DescendantTrivia(descendIntoTrivia = true) do
                match trivia.GetStructure() with
                | :? PragmaWarningDirectiveTriviaSyntax as directive ->
                    let disables = directive.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword)

                    if disables then
                        for errorCode in directive.ErrorCodes do
                            match errorCode with
                            | :? IdentifierNameSyntax as identifier ->
                                if String.Equals(identifier.Identifier.ValueText, Rs0030, StringComparison.Ordinal) then
                                    findings.Add
                                        { Rule = "BANNED.suppression"
                                          Path = path
                                          Line = RuleLocation.lineOfNode directive
                                          Message = "#pragma warning disable RS0030 is banned" }
                            | _ -> ()
                | _ -> ()

            for node in source.Tree.GetRoot().DescendantNodes() do
                match node with
                | :? AttributeSyntax as attribute ->
                    match attributeSuppression model attribute with
                    | Some(category, checkId, _, hasJustification) when
                        String.Equals(category, "ApiDesign", StringComparison.Ordinal)
                        && String.Equals(checkId, Rs0030, StringComparison.Ordinal)
                        ->
                        let attributeList = attribute.Parent :?> AttributeListSyntax

                        let isAssembly =
                            not (isNull attributeList.Target)
                            && String.Equals(attributeList.Target.Identifier.ValueText, "assembly", StringComparison.Ordinal)

                        if isAssembly then
                            findings.Add
                                { Rule = "BANNED.suppression"
                                  Path = path
                                  Line = RuleLocation.lineOfNode attribute
                                  Message = "assembly-level SuppressMessage for RS0030 is banned" }
                        else
                            let target = declaredTarget model attribute

                            let targetName =
                                if isNull target then
                                    ""
                                else
                                    memberName target

                            let hasWaiver = waivers.Contains targetName

                            if not hasJustification || not hasWaiver then
                                let message =
                                    if not hasJustification then
                                        "member-level RS0030 suppression needs a Justification"
                                    elif not hasWaiver then
                                        sprintf "no temporary RS0030 waiver entry matches '%s'" targetName
                                    else
                                        "RS0030 suppression is not allowed"

                                findings.Add
                                    { Rule = "BANNED.justification"
                                      Path = path
                                      Line = RuleLocation.lineOfNode attribute
                                      Message = message }
                    | _ -> ()
                | _ -> ()

        let editorConfigFiles =
            set.Projects
            |> List.collect (fun (project, _, _) -> project.EditorConfigFiles)
            |> List.distinct

        if not editorConfigFiles.IsEmpty then
            let configs = List<AnalyzerConfig>()

            let configPaths =
                [ for path in editorConfigFiles do
                      if File.Exists path then
                          configs.Add(AnalyzerConfig.Parse(File.ReadAllText path, path))
                          yield path ]

            if configs.Count > 0 then
                let configSet = AnalyzerConfigSet.Create(configs)

                let flag (configPath: string) =
                    let relative =
                        plan.Files
                        |> List.tryFind (fun file -> String.Equals(Path.GetFullPath file.FullPath, Path.GetFullPath configPath, StringComparison.Ordinal))
                        |> Option.map (fun file -> file.RelativePath)
                        |> Option.defaultValue (Path.GetFileName configPath)

                    findings.Add
                        { Rule = "BANNED.suppression"
                          Path = relative
                          Line = 0
                          Message = "an editorconfig analyzer option sets RS0030 severity" }

                if configSet.GlobalConfigOptions.TreeOptions.ContainsKey Rs0030 then
                    flag (List.head configPaths)

                for source in set.Sources do
                    let options = configSet.GetOptionsForSourcePath source.File.FullPath

                    if options.TreeOptions.ContainsKey Rs0030 then
                        flag (List.head configPaths)

        for evaluation in plan.Evaluations do
            let project = JsonRead.stringOr "project" "" evaluation

            for property in [ "NoWarn"; "WarningsNotAsErrors" ] do
                match JsonRead.tryProperty property evaluation with
                | Some value when value.ValueKind = JsonValueKind.String ->
                    let items = MsBuildList.items (ParsedText.ofJsonString value)

                    if items |> List.exists (fun item -> String.Equals(item, Rs0030, StringComparison.OrdinalIgnoreCase)) then
                        findings.Add
                            { Rule = "BANNED.suppression"
                              Path = project
                              Line = 0
                              Message = sprintf "evaluated %s contains RS0030" property }
                | _ -> ()

        if plan.FixtureMode then
            let checkConfig (path: string) =
                try
                    let config = AnalyzerConfig.Parse(File.ReadAllText path, path)
                    let configSet = AnalyzerConfigSet.Create([ config ])

                    let hasEntry =
                        configSet.GlobalConfigOptions.TreeOptions.ContainsKey Rs0030

                    if hasEntry then
                        let relative =
                            Path.GetRelativePath(plan.ScanRoot, path)

                        findings.Add
                            { Rule = "BANNED.suppression"
                              Path = relative
                              Line = 0
                              Message = "an editorconfig analyzer option sets RS0030 severity" }
                with _ ->
                    ()

            for path in Directory.EnumerateFiles(plan.ScanRoot, ".editorconfig", SearchOption.AllDirectories) do
                checkConfig path

            for path in Directory.EnumerateFiles(plan.ScanRoot, "*.props", SearchOption.AllDirectories) do
                try
                    let document = XDocument.Load path

                    for element in document.Descendants() do
                        if
                            String.Equals(element.Name.LocalName, "NoWarn", StringComparison.Ordinal)
                            || String.Equals(element.Name.LocalName, "WarningsNotAsErrors", StringComparison.Ordinal)
                        then
                            let items = MsBuildList.items (ParsedText.ofXmlValue element)

                            if items |> List.exists (fun item -> String.Equals(item, Rs0030, StringComparison.OrdinalIgnoreCase)) then
                                let relative =
                                    Path.GetRelativePath(plan.ScanRoot, path)

                                findings.Add
                                    { Rule = "BANNED.suppression"
                                      Path = relative
                                      Line = 0
                                      Message = sprintf "%s contains RS0030" element.Name.LocalName }
                with _ ->
                    ()

    let private readListLines (path: string) : string list =
        if not (File.Exists path) then
            []
        else
            let text = SourceText.From(File.ReadAllText path)

            [ for line in text.Lines do
                  let value = line.ToString()

                  if not (String.IsNullOrWhiteSpace value) then
                      yield value ]

    let private checkSymbols
        (set: CompilationSet)
        (plan: ScanPlan)
        (findings: ResizeArray<RuleFinding>)
        : unit =
        let rootPath = Path.Combine(plan.ScanRoot, "BannedSymbols.txt")
        let testsPath = Path.Combine(plan.ScanRoot, "tests", "BannedSymbols.txt")
        let compilations = [ for _, compilation, _ in set.Projects -> compilation ]

        let resolveLine (line: string) : bool =
            compilations
            |> List.exists (fun compilation ->
                let resolved = DocumentationCommentId.GetSymbolsForDeclarationId(line, compilation)
                resolved.Length > 0)

        let headLines =
            [ for path in [ rootPath; testsPath ] do
                  if File.Exists path then
                      for line in readListLines path do
                          yield path, line ]

        if not headLines.IsEmpty then
            for index, (path, line) in List.indexed headLines do
                if not (resolveLine line) then
                    let relative =
                        plan.Files
                        |> List.tryFind (fun file -> String.Equals(Path.GetFullPath file.FullPath, Path.GetFullPath path, StringComparison.Ordinal))
                        |> Option.map (fun file -> file.RelativePath)
                        |> Option.defaultValue (Path.GetFileName path)

                    findings.Add
                        { Rule = "BANNED.symbols"
                          Path = relative
                          Line = index + 1
                          Message = sprintf "BannedSymbols line does not resolve to a symbol: %s" line }

            let headSet = headLines |> List.map snd |> Set.ofList

            for baseLine in plan.BannedBaseLines do
                if not (headSet.Contains baseLine) then
                    findings.Add
                        { Rule = "BANNED.symbols"
                          Path = "BannedSymbols.txt"
                          Line = 0
                          Message = sprintf "BannedSymbols removed a line present at the base: %s" baseLine }

    let private checkFixtureApi
        (set: CompilationSet)
        (plan: ScanPlan)
        (findings: ResizeArray<RuleFinding>)
        : unit =
        if plan.FixtureMode then
            let isBannedAssemblyFile (path: string) =
                let name = Path.GetFileName path
                String.Equals(name, "Microsoft.CodeAnalysis.BannedApiAnalyzers.dll", StringComparison.OrdinalIgnoreCase)
                || String.Equals(name, "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll", StringComparison.OrdinalIgnoreCase)

            let analyzerDirectories =
                set.Projects
                |> List.collect (fun (project, _, _) -> project.Analyzers)
                |> List.filter isBannedAssemblyFile
                |> List.map Path.GetDirectoryName
                |> List.distinct

            let analyzers = ResizeArray<DiagnosticAnalyzer>()

            for directory in analyzerDirectories do
                for assemblyPath in Directory.EnumerateFiles(directory, "*.dll") do
                    if isBannedAssemblyFile assemblyPath then
                        try
                            let _, types = ProjectCompilation.loadAnalyzerDirectory directory assemblyPath

                            for candidate in types do
                                if
                                    not candidate.IsAbstract
                                    && not candidate.IsInterface
                                    && typeof<DiagnosticAnalyzer>.IsAssignableFrom candidate
                                    && not (typeof<DiagnosticSuppressor>.IsAssignableFrom candidate)
                                then
                                    try
                                        analyzers.Add(Activator.CreateInstance(candidate) :?> DiagnosticAnalyzer)
                                    with _ ->
                                        ()
                        with _ ->
                            ()

            if analyzers.Count > 0 then
                let analyzersArray = analyzers.ToImmutableArray()
                let symbolsPath =
                    let testsSymbols = Path.Combine(plan.RepoRoot, "tests", "BannedSymbols.txt")

                    let fixtureUsesTests =
                        plan.Files
                        |> List.exists (fun file ->
                            String.Equals(file.Area, "tests", StringComparison.Ordinal))

                    if fixtureUsesTests && File.Exists testsSymbols then
                        testsSymbols
                    else
                        Path.Combine(plan.RepoRoot, "BannedSymbols.txt")

                let additional =
                    if File.Exists symbolsPath then
                        ImmutableArray.Create<AdditionalText>(
                            BannedText("BannedSymbols.txt", File.ReadAllText symbolsPath)
                        )
                    else
                        ImmutableArray<AdditionalText>.Empty

                let analyzerOptions = AnalyzerOptions(additional)

                for project, compilation, _ in set.Projects do
                    try
                        let withAnalyzers =
                            CompilationWithAnalyzers(compilation, analyzersArray, analyzerOptions)

                        let diagnostics =
                            withAnalyzers.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult()

                        for diagnostic in diagnostics do
                            if String.Equals(diagnostic.Id, Rs0030, StringComparison.Ordinal) then
                                let span = diagnostic.Location.GetLineSpan()

                                let relative =
                                    if isNull span.Path || String.IsNullOrEmpty span.Path then
                                        project.RelativePath
                                    else
                                        let fullPath = Path.GetFullPath span.Path

                                        plan.Files
                                        |> List.tryFind (fun file ->
                                            String.Equals(Path.GetFullPath file.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                                        |> Option.map (fun file -> file.RelativePath)
                                        |> Option.defaultValue project.RelativePath

                                let line =
                                    if span.StartLinePosition.Line >= 0 then
                                        span.StartLinePosition.Line + 1
                                    else
                                        0

                                findings.Add
                                    { Rule = Rs0030
                                      Path = relative
                                      Line = line
                                      Message = diagnostic.GetMessage() }
                    with ex ->
                        findings.Add
                            { Rule = "SCAN.host"
                              Path = project.RelativePath
                              Line = 0
                              Message = sprintf "banned API analyzer failed: %s" ex.Message }

    let run (set: CompilationSet) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()
        checkSuppressions set plan findings
        checkSymbols set plan findings
        checkFixtureApi set plan findings

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule) |> Seq.toList
