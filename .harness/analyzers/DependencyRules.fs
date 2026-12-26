namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Reflection
open System.Text.Json
open System.Xml
open System.Xml.Linq
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax

module DependencyRules =

    [<Literal>]
    let private RuleId = "DEPEND.prohibited-source"

    let private hasProhibitedSegments clientOnly (segments: ParsedText list) =
        let rec walk values =
            match values with
            | first :: (second :: third :: _ as tail) ->
                let hit =
                    ParsedText.equals(first, RuleTable.microsoft, StringComparison.OrdinalIgnoreCase)
                    && ParsedText.equals(second, RuleTable.identity, StringComparison.OrdinalIgnoreCase)
                    && (not clientOnly
                        || ParsedText.startsWith(third, RuleTable.client, StringComparison.OrdinalIgnoreCase))
                if hit then 1 + walk tail else walk tail
            | _ -> 0

        walk segments

    let private containsProhibitedSegments clientOnly (segments: ParsedText list) =
        hasProhibitedSegments clientOnly segments > 0

    let rec private nameSegments (node: SyntaxNode) tail =
        match node with
        | :? QualifiedNameSyntax as qualified -> nameSegments qualified.Left (nameSegments qualified.Right tail)
        | :? MemberAccessExpressionSyntax as access -> nameSegments access.Expression (nameSegments access.Name tail)
        | :? AliasQualifiedNameSyntax as alias -> nameSegments alias.Name tail
        | :? SimpleNameSyntax as simple -> ParsedText.ofSyntaxValueText simple.Identifier :: tail
        | _ -> []

    let rec private symbolNamespaceSegments (symbol: ISymbol) =
        let rec collect (namespaceSymbol: INamespaceSymbol) tail =
            if isNull namespaceSymbol || namespaceSymbol.IsGlobalNamespace then
                tail
            else
                collect namespaceSymbol.ContainingNamespace (ParsedText.ofSyntaxValueText(namespaceSymbol :> ISymbol) :: tail)

        match symbol with
        | null -> []
        | :? IAliasSymbol as alias -> symbolNamespaceSegments alias.Target
        | :? INamespaceSymbol as namespaceSymbol -> collect namespaceSymbol []
        | _ -> collect symbol.ContainingNamespace []

    let rec private referencesProhibitedNamespace (model: SemanticModel) (node: SyntaxNode) =
        let info = model.GetSymbolInfo(node)
        let isProhibited symbol = containsProhibitedSegments true (symbolNamespaceSegments symbol)

        if isProhibited info.Symbol || (info.CandidateSymbols |> Seq.exists isProhibited) then
            true
        else
            match node with
            | :? IdentifierNameSyntax as identifier -> isProhibited (model.GetAliasInfo(identifier))
            | :? MemberAccessExpressionSyntax as access -> referencesProhibitedNamespace model access.Expression
            | _ -> false

    let private textSegments (text: ParsedText) = ParsedText.tokens(text, RuleTable.dot)

    // The installer and CLI must spell the downloaded package and feed URLs in source constants.
    // This exception covers only those four string-literal initializers in the pin manifest; every
    // using, namespace, symbol reference, XML, lock and binary prohibition remains enforced.
    let private packageLiteralFields =
        set [ "PackageId"; "PackageIdLower"; "PrimaryFeed"; "FallbackFeed" ]

    let private isAllowlistedPackageLiteral (filePath: string) (token: SyntaxToken) =
        if not (String.Equals(filePath, "src/Ghcp/Platform/Windows/MsalRuntimePins.cs", StringComparison.Ordinal)) then
            false
        else
            match token.Parent with
            | :? LiteralExpressionSyntax as literal ->
                match literal.Parent with
                | :? EqualsValueClauseSyntax as clause ->
                    match clause.Parent with
                    | :? VariableDeclaratorSyntax as declarator ->
                        packageLiteralFields.Contains declarator.Identifier.Text
                        && (match declarator.Parent with
                            | :? VariableDeclarationSyntax as declaration ->
                                match declaration.Parent with
                                | :? FieldDeclarationSyntax as field ->
                                    (field.Modifiers |> Seq.exists (fun modifier -> modifier.IsKind SyntaxKind.ConstKeyword))
                                    && (match field.Parent with
                                        | :? ClassDeclarationSyntax as declaringType ->
                                            String.Equals(declaringType.Identifier.Text, "MsalRuntimePins", StringComparison.Ordinal)
                                        | _ -> false)
                                | _ -> false
                            | _ -> false)
                    | _ -> false
                | _ -> false
            | _ -> false

    let private packageConstantField (model: SemanticModel) (node: SyntaxNode) =
        match node with
        | :? IdentifierNameSyntax ->
            match model.GetSymbolInfo(node).Symbol with
            | :? IFieldSymbol as field
                when packageLiteralFields.Contains field.Name
                     && not (isNull field.ContainingType)
                     && String.Equals(
                         field.ContainingType.ToDisplayString(),
                         "Ghcp.Platform.Windows.MsalRuntimePins",
                         StringComparison.Ordinal) -> Some field
            | _ -> None
        | _ -> None

    let private hasProhibitedPath item =
        // Project paths can use either separator regardless of the scanner's OS.
        ParsedText.tokens(item, RuleTable.forwardSlash)
        |> List.exists (fun segment ->
            ParsedText.tokens(segment, RuleTable.backslash)
            |> List.exists (textSegments >> containsProhibitedSegments false))

    let private hasProhibitedNamespace (compilation: Compilation) =
        let rec contains (ns: INamespaceSymbol) =
            containsProhibitedSegments true (symbolNamespaceSegments ns)
            || (ns.GetNamespaceMembers() |> Seq.exists contains)

        // Include every referenced assembly, even a reference with only an extern alias. The
        // merged global namespace by itself would not prove that semantic lookup is unnecessary.
        contains compilation.Assembly.GlobalNamespace
        || (compilation.SourceModule.ReferencedAssemblySymbols |> Seq.exists (fun assembly -> contains assembly.GlobalNamespace))

    let private checkCSharp checkBoundReferences (source: ScanSource) (findings: ResizeArray<RuleFinding>) =
        let root = source.Tree.GetRoot()
        let model = source.SemanticModel

        let report line message =
            findings.Add { Rule = RuleId; Path = source.File.RelativePath; Line = line; Message = message }

        let checkReference (node: SyntaxNode) name kind =
            if containsProhibitedSegments true (nameSegments name []) || (checkBoundReferences && referencesProhibitedNamespace model name) then
                report (RuleLocation.lineOfNode node) (sprintf "prohibited Microsoft.Identity.Client* %s" kind)

        for node in root.DescendantNodes() do
            match node with
            | :? UsingDirectiveSyntax as directive when not (isNull directive.Name) ->
                checkReference directive directive.Name "using directive"
            | :? BaseNamespaceDeclarationSyntax as declaration ->
                if checkBoundReferences && containsProhibitedSegments true (symbolNamespaceSegments (model.GetDeclaredSymbol declaration)) then
                    report (RuleLocation.lineOfNode declaration) "prohibited Microsoft.Identity.Client* namespace"
            | :? NameSyntax
            | :? MemberAccessExpressionSyntax
            | :? MemberBindingExpressionSyntax ->
                match node.Parent with
                | :? QualifiedNameSyntax
                | :? AliasQualifiedNameSyntax
                | :? MemberAccessExpressionSyntax
                | :? MemberBindingExpressionSyntax
                | :? UsingDirectiveSyntax
                | :? BaseNamespaceDeclarationSyntax -> ()
                | _ -> checkReference node node "reference"
            | _ -> ()

        for token in root.DescendantTokens() do
            if RuleOperations.isStringToken token then
                let segments = textSegments (ParsedText.ofSyntaxValueText token)

                if containsProhibitedSegments true segments && not (isAllowlistedPackageLiteral source.File.RelativePath token) then
                    report (RuleLocation.lineOfToken token) "prohibited Microsoft.Identity.Client* literal"

        // A concatenation or constant interpolation can spell a package name without any single
        // prohibited token. The semantic constant value catches those split literal bypasses.
        for node in root.DescendantNodes() do
            match node with
            | :? ExpressionSyntax as expression when not (expression :? LiteralExpressionSyntax) ->
                let value = model.GetConstantValue expression
                match value with
                | value when value.HasValue && (value.Value :? string) ->
                    let constant = value.Value :?> string
                    let literal = SymbolDisplay.FormatLiteral(constant, true)
                    let token = SyntaxFactory.ParseToken literal
                    let segments = textSegments (ParsedText.ofSyntaxValueText token)
                    let mutable allowedCount = 0
                    for child in expression.DescendantNodesAndSelf() do
                        match packageConstantField model child with
                        | Some field ->
                            match field.ConstantValue with
                            | :? string as text ->
                                let fieldLiteral = SymbolDisplay.FormatLiteral(text, true)
                                let fieldToken = SyntaxFactory.ParseToken fieldLiteral
                                allowedCount <-
                                    allowedCount
                                    + hasProhibitedSegments true (textSegments (ParsedText.ofSyntaxValueText fieldToken))
                            | _ -> ()
                        | None -> ()
                    if hasProhibitedSegments true segments > allowedCount then
                        report (RuleLocation.lineOfNode expression) "prohibited Microsoft.Identity.Client* literal"
                | _ -> ()
            | _ -> ()

    let private checkXml (file: FilePlan) (findings: ResizeArray<RuleFinding>) =
        if File.Exists file.FullPath then
            let document = XDocument.Load(file.FullPath, LoadOptions.SetLineInfo)

            let hasProhibitedReferenceIdentity (node: XObject) =
                match node with
                | :? XAttribute as attribute
                    when String.Equals(attribute.Name.LocalName, "Include", StringComparison.OrdinalIgnoreCase)
                         && String.Equals(attribute.Parent.Name.LocalName, "Reference", StringComparison.OrdinalIgnoreCase) ->
                    try
                        let identity = AssemblyName(attribute.Value)
                        ParsedText.startsWith(identity, RuleTable.identityClientAssembly, StringComparison.OrdinalIgnoreCase)
                    with
                    | :? ArgumentException
                    | :? FileLoadException -> false
                | _ -> false

            let checkValue (node: XObject) =
                if hasProhibitedReferenceIdentity node
                   || (ParsedText.tokens(ParsedText.ofXmlValue node, MsBuildItemSeparators)
                       |> List.exists hasProhibitedPath) then
                    let line =
                        match box node with
                        | :? IXmlLineInfo as info when info.HasLineInfo() -> info.LineNumber
                        | _ -> 0

                    findings.Add
                        { Rule = RuleId
                          Path = file.RelativePath
                          Line = line
                          Message = "prohibited Microsoft.Identity.Client* XML value" }

            for element in document.Descendants() do
                for attribute in element.Attributes() do
                    checkValue attribute

                if not element.HasElements then
                    checkValue element

    let private checkResolvedReferences
        (projects: ProjectPlan list)
        (compilations: (ProjectPlan * CSharpCompilation) list)
        (findings: ResizeArray<RuleFinding>)
        =
        let report path message = findings.Add { Rule = RuleId; Path = path; Line = 0; Message = message }
        let resolvedPaths = Dictionary<string, string list>(StringComparer.Ordinal)
        for project in projects do
            let json = project.Properties.["GhcpResolvedReferencePaths"].GetString()
            let paths =
                match resolvedPaths.TryGetValue json with
                | true, cached -> cached
                | _ ->
                    use document = JsonDocument.Parse json
                    let value =
                        [ for item in document.RootElement.EnumerateArray() do
                              if hasProhibitedPath (ParsedText.ofJsonString item) then yield item.GetString() ]
                    resolvedPaths.Add(json, value)
                    value
            for path in paths do report project.RelativePath (sprintf "prohibited resolved reference path '%s'" path)

        let inspected = HashSet<CSharpCompilation>()
        for project, compilation in compilations do
            if inspected.Add compilation then
                for reference in compilation.References do
                    match compilation.GetAssemblyOrModuleSymbol reference with
                    | :? IAssemblySymbol as assembly
                        when ParsedText.startsWith(ParsedText.ofSyntaxValueText(assembly :> ISymbol), RuleTable.identityClientAssembly, StringComparison.OrdinalIgnoreCase) ->
                        report project.RelativePath (sprintf "prohibited reference assembly identity '%s'" assembly.Identity.Name)
                    | _ -> ()

    let private checkLock (file: FilePlan) (findings: ResizeArray<RuleFinding>) =
        if File.Exists file.FullPath then
            use stream = File.OpenRead file.FullPath
            use document = JsonDocument.Parse stream

            let rec walk (element: JsonElement) =
                match element.ValueKind with
                | JsonValueKind.Object ->
                    for property in element.EnumerateObject() do
                        let segments = textSegments (ParsedText.ofJsonString property)

                        if containsProhibitedSegments false segments then
                            findings.Add
                                { Rule = RuleId
                                  Path = file.RelativePath
                                  Line = 0
                                  Message = sprintf "prohibited lock id '%s'" property.Name }

                        walk property.Value
                | JsonValueKind.Array ->
                    for item in element.EnumerateArray() do
                        walk item
                | _ -> ()

            walk document.RootElement

    /// Plan-only inputs, read once per scan rather than once per compiled cell.
    let runPlan (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()
        checkResolvedReferences plan.Projects ([]: (ProjectPlan * CSharpCompilation) list) findings

        for file in plan.Files do
            if file.Kind = "xml" then
                checkXml file findings
            elif file.Kind = "lock" then
                checkLock file findings

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule) |> Seq.toList

    /// Compilation-dependent checks for one build cell.
    let runCell (set: CompilationSet) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()
        let usesProhibitedNamespace = Dictionary<CSharpCompilation, bool>()
        checkResolvedReferences ([]: ProjectPlan list) [ for project, compilation, _ in set.Projects -> project, compilation ] findings

        for source in set.Sources do
            if source.File.Kind = "cs" then
                let checkBoundReferences =
                    match usesProhibitedNamespace.TryGetValue source.Compilation with
                    | true, value -> value
                    | false, _ ->
                        let value = hasProhibitedNamespace source.Compilation
                        usesProhibitedNamespace.Add(source.Compilation, value)
                        value
                checkCSharp checkBoundReferences source findings

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule) |> Seq.toList