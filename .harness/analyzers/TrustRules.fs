namespace Ghcp.Harness

open System
open System.Collections.Generic
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax
open Microsoft.CodeAnalysis.Operations

module TrustRules =

    [<Literal>]
    let private SnapshotPath = "tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs"

    [<Literal>]
    let private TrustAnchorsPath = "src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs"

    [<Literal>]
    let private HttpClientSetupPath = "src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs"

    let private bannedNameLiterals : RuleText list =
        [ "X509Store"
          "SslStreamCertificateContext"
          "X509VerificationFlags"
          "RemoteCertificateValidationCallback"
          "ServerCertificateCustomValidationCallback"
          "DangerousAcceptAnyServerCertificateValidator"
          "PersistKeySet"
          "MachineKeySet" ]
        |> List.map (fun value ->
            RuleText.ofRuleTable
                { Rule = "TRUST.banned-name-literal"
                  Value = value })

    let private isSnapshot (path: string) =
        String.Equals(path, SnapshotPath, StringComparison.Ordinal)

    let private isTrustAnchors (path: string) =
        String.Equals(path, TrustAnchorsPath, StringComparison.Ordinal)

    let private isHttpClientSetup (path: string) =
        String.Equals(path, HttpClientSetupPath, StringComparison.Ordinal)

    let private isSource (file: FilePlan) =
        String.Equals(file.Area, "src", StringComparison.Ordinal)

    let private isTests (file: FilePlan) =
        String.Equals(file.Area, "tests", StringComparison.Ordinal)

    let private typeName (symbolType: ITypeSymbol) : string =
        if isNull symbolType then
            ""
        else
            symbolType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)

    let private namespaceName (symbolType: ITypeSymbol) : string =
        match symbolType with
        | :? INamedTypeSymbol as named when not (isNull named.ContainingNamespace) ->
            named.ContainingNamespace.ToDisplayString()
        | _ -> ""

    let private isNamedType (ns: string) (name: string) (symbolType: ITypeSymbol) : bool =
        match symbolType with
        | :? INamedTypeSymbol as named ->
            String.Equals(named.Name, name, StringComparison.Ordinal)
            && String.Equals(namespaceName named, ns, StringComparison.Ordinal)
        | _ -> false

    let private isX509StoreType (symbolType: ITypeSymbol) =
        isNamedType "System.Security.Cryptography.X509Certificates" "X509Store" symbolType

    let private isOpenFlagsType (symbolType: ITypeSymbol) =
        isNamedType "System.Security.Cryptography.X509Certificates" "OpenFlags" symbolType

    let private isX509VerificationFlagsType (symbolType: ITypeSymbol) =
        isNamedType "System.Security.Cryptography.X509Certificates" "X509VerificationFlags" symbolType

    let private isHandlerType (symbolType: ITypeSymbol) =
        isNamedType "System.Net.Http" "SocketsHttpHandler" symbolType
        || isNamedType "System.Net.Http" "HttpClientHandler" symbolType

    let private isHttpClientSetupField (operation: IOperation) : bool =
        match operation with
        | :? IFieldReferenceOperation as field ->
            field.Field.IsConst
            && not (isNull field.Field.ContainingType)
            && String.Equals(
                field.Field.ContainingType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                "Ghcp.Features.UpstreamDispatch.CopilotHttpClientSetup",
                StringComparison.Ordinal
            )
        | _ -> false

    let rec private assignmentTargetName (operation: IOperation) : string option =
        match operation with
        | :? IPropertyReferenceOperation as property -> Some property.Property.Name
        | :? IFieldReferenceOperation as field -> Some field.Field.Name
        | :? IDynamicMemberReferenceOperation as dynamicMember -> Some dynamicMember.MemberName
        | :? IConversionOperation as conversion -> assignmentTargetName conversion.Operand
        | :? IParenthesizedOperation as parenthesized -> assignmentTargetName parenthesized.Operand
        | _ -> None

    let private isChainPolicyTarget (name: string) =
        String.Equals(name, "CertificateChainPolicy", StringComparison.Ordinal)
        || String.Equals(name, "ServerCertificateChain", StringComparison.Ordinal)

    let private storeMutationNames = set [ "Open"; "Add"; "AddRange"; "Remove"; "RemoveRange" ]

    let private parseTemplateStatement (text: string) : StatementSyntax =
        let source = sprintf "class __GhcpTemplate { void M() { %s } }" text
        let tree = CSharpSyntaxTree.ParseText(source)

        let methodNode =
            tree.GetRoot().DescendantNodes()
            |> Seq.find (fun node -> node :? MethodDeclarationSyntax)
            :?> MethodDeclarationSyntax

        methodNode.Body.Statements
        |> Seq.head

    let private templateUsing =
        parseTemplateStatement "using var store = new X509Store(name, location);"

    let private templateOpen =
        parseTemplateStatement "store.Open(OpenFlags.ReadOnly);"

    let private templateForEach =
        parseTemplateStatement "foreach (X509Certificate2 certificate in store.Certificates) { }"
        :?> ForEachStatementSyntax

    let private referencesStoreOrFlag (model: SemanticModel) (statement: StatementSyntax) : bool =
        let mutable found = false

        for node in statement.DescendantNodesAndSelf() do
            if not found then
                let nearestStatement =
                    node.Ancestors()
                    |> Seq.filter (fun ancestor -> ancestor :? StatementSyntax)
                    |> Seq.tryHead

                let belongsToStatement =
                    match nearestStatement with
                    | None -> true
                    | Some value -> obj.ReferenceEquals(value, statement)

                if belongsToStatement then
                    match node with
                    | :? IdentifierNameSyntax as identifier ->
                        if String.Equals(identifier.Identifier.ValueText, "store", StringComparison.Ordinal) then
                            found <- true
                        else
                            let symbol = model.GetSymbolInfo(identifier).Symbol

                            if not (isNull symbol) then
                                let symbolType =
                                    match symbol with
                                    | :? ITypeSymbol as value -> value
                                    | _ -> symbol.ContainingType

                                if
                                    (not (isNull symbolType)
                                     && (isX509StoreType symbolType || isOpenFlagsType symbolType))
                                    || String.Equals(symbol.Name, "store", StringComparison.Ordinal)
                                then
                                    found <- true
                    | _ -> ()

        found

    let private forEachHeaderMatches (actual: ForEachStatementSyntax) : bool =
        SyntaxFactory.AreEquivalent(actual.Type :> SyntaxNode, templateForEach.Type :> SyntaxNode)
        && String.Equals(actual.Identifier.ValueText, templateForEach.Identifier.ValueText, StringComparison.Ordinal)
        && SyntaxFactory.AreEquivalent(actual.Expression :> SyntaxNode, templateForEach.Expression :> SyntaxNode)

    let private checkSnapshot (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        let model = source.SemanticModel
        let root = source.Tree.GetRoot()
        let visitStatement (statement: StatementSyntax) =
            let hasNestedStatement =
                statement.DescendantNodes()
                |> Seq.exists (fun node -> not (obj.ReferenceEquals(node, statement)) && node :? StatementSyntax)

            if not hasNestedStatement then
                if referencesStoreOrFlag model statement then
                    let allowed =
                        match statement with
                        | :? LocalDeclarationStatementSyntax -> SyntaxFactory.AreEquivalent(statement, templateUsing)
                        | :? ExpressionStatementSyntax -> SyntaxFactory.AreEquivalent(statement, templateOpen)
                        | :? ForEachStatementSyntax as forEach -> forEachHeaderMatches forEach
                        | _ -> false

                    if not allowed then
                        findings.Add
                            { Rule = "TRUST.snapshot-allowlist"
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfNode statement
                              Message =
                                "trust-store snapshot may use a store only as the three allowlisted statements" }
            elif statement :? ForEachStatementSyntax then
                let forEach = statement :?> ForEachStatementSyntax

                if referencesStoreOrFlag model statement && not (forEachHeaderMatches forEach) then
                    findings.Add
                        { Rule = "TRUST.snapshot-allowlist"
                          Path = source.File.RelativePath
                          Line = RuleLocation.lineOfNode statement
                          Message = "trust-store snapshot foreach header is not the allowlisted form" }

        for statement in root.DescendantNodes() do
            match statement with
            | :? StatementSyntax as value -> visitStatement value
            | _ -> ()

    let private checkDeclarationNames (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        let shadowTypes = set [ "OpenFlags"; "X509Store"; "StoreName"; "StoreLocation" ]
        let model = source.SemanticModel

        for node in source.Tree.GetRoot().DescendantNodes() do
            match node with
            | :? BaseTypeDeclarationSyntax as declaration ->
                let symbol = model.GetDeclaredSymbol(declaration)

                if not (isNull symbol) && shadowTypes.Contains symbol.Name then
                    findings.Add
                        { Rule = "TRUST.shadow-trust-type"
                          Path = source.File.RelativePath
                          Line = RuleLocation.lineOfNode declaration
                          Message = sprintf "declaring trust-store type '%s' shadows the BCL type" symbol.Name }
            | :? MethodDeclarationSyntax as methodDeclaration ->
                let symbol = model.GetDeclaredSymbol(methodDeclaration)

                if
                    not (isNull symbol)
                    && symbol.IsExtensionMethod
                    && String.Equals(symbol.Name, "Open", StringComparison.Ordinal)
                then
                    findings.Add
                        { Rule = "TRUST.shadow-trust-type"
                          Path = source.File.RelativePath
                          Line = RuleLocation.lineOfNode methodDeclaration
                          Message = "extension method named 'Open' is banned by trust-guard" }
            | _ -> ()

    let private checkTokens (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        for token in source.Tree.GetRoot().DescendantTokens() do
            let isIdentifierOrKeyword =
                token.IsKind(SyntaxKind.IdentifierToken) || SyntaxFacts.IsKeywordKind(token.Kind())

            if isIdentifierOrKeyword && not (String.Equals(token.Text, token.ValueText, StringComparison.Ordinal)) then
                findings.Add
                    { Rule = "TRUST.unicode-escape"
                      Path = source.File.RelativePath
                      Line = RuleLocation.lineOfToken token
                      Message = sprintf "token '%s' decodes to '%s' via an escape or prefix" token.Text token.ValueText }

            let isStringLike =
                token.IsKind(SyntaxKind.StringLiteralToken)
                || token.IsKind(SyntaxKind.InterpolatedStringTextToken)
                || token.IsKind(SyntaxKind.Utf8StringLiteralToken)

            if isStringLike then
                let literal = ParsedText.ofSyntaxValueText token

                for banned in bannedNameLiterals do
                    if ParsedText.contains (literal, banned) then
                        findings.Add
                            { Rule = "TRUST.banned-name-literal"
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfToken token
                              Message =
                                sprintf "string literal names banned trust API '%s'" (RuleText.value banned) }

    let private checkSymbols (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        let model = source.SemanticModel
        let path = source.File.RelativePath
        let inSnapshot = isSnapshot path

        let report rule line message =
            findings.Add
                { Rule = rule
                  Path = path
                  Line = line
                  Message = message }

        for node in source.Tree.GetRoot().DescendantNodes() do
            match node with
            | :? SimpleNameSyntax as simpleName ->
                let info = model.GetSymbolInfo(simpleName)
                let symbol = info.Symbol

                if not (isNull symbol) then
                    let symbolType =
                        match symbol with
                        | :? ITypeSymbol as symbolType -> symbolType
                        | _ -> symbol.ContainingType

                    let line = RuleLocation.lineOfNode simpleName

                    if isNamedType "System.Net.Security" "SslStreamCertificateContext" symbolType then
                        report "TRUST.banned-certificate-context" line "banned server certificate context type 'SslStreamCertificateContext'"

                    if
                        isNamedType "System.Net.Security" "SslCertificateTrust" symbolType
                        || String.Equals(symbol.Name, "SslCertificateTrust", StringComparison.Ordinal)
                    then
                        report "TRUST.banned-store-access" line "banned certificate-store or validation API 'SslCertificateTrust'"

                    if
                        (not inSnapshot)
                        && (String.Equals(symbol.Name, "DangerousAcceptAnyServerCertificateValidator", StringComparison.Ordinal)
                            || String.Equals(symbol.Name, "ServerCertificateCustomValidationCallback", StringComparison.Ordinal)
                            || String.Equals(symbol.Name, "AllowUnknownCertificateAuthority", StringComparison.Ordinal))
                    then
                        report
                            "TRUST.banned-store-access"
                            line
                            (sprintf "banned certificate-store or validation API '%s'" symbol.Name)

                    if isX509VerificationFlagsType (symbol.ContainingType) && isSource source.File then
                        report "TRUST.banned-verification-flags" line "banned verification-flag override"

                    if
                        String.Equals(symbol.Name, "PersistKeySet", StringComparison.Ordinal)
                        || String.Equals(symbol.Name, "MachineKeySet", StringComparison.Ordinal)
                    then
                        report
                            "TRUST.macos-key-storage"
                            line
                            (sprintf "PKCS#12 persistence flag '%s' is banned; load with default flags" symbol.Name)

                    if
                        isSource source.File
                        && not (isTrustAnchors path)
                        && (String.Equals(symbol.Name, "RemoteCertificateValidationCallback", StringComparison.Ordinal)
                            || isNamedType "System.Net.Security" "RemoteCertificateValidationCallback" symbolType)
                    then
                        report
                            "TRUST.remote-callback-allowlist"
                            line
                            "RemoteCertificateValidationCallback belongs only in UpstreamTrustAnchors.cs"
            | _ -> ()

    let private checkOperations (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        let model = source.SemanticModel
        let path = source.File.RelativePath
        let inSnapshot = isSnapshot path

        let report rule line message =
            findings.Add
                { Rule = rule
                  Path = path
                  Line = line
                  Message = message }

        let inspectOperation (operation: IOperation option) =
            match operation with
            | None -> ()
            | Some op ->
                match op with
                | :? IObjectCreationOperation as creation ->
                    let line = RuleLocation.lineOfNode creation.Syntax

                    if isX509StoreType creation.Type && not inSnapshot then
                        report "TRUST.banned-store-access" line "constructing X509Store is banned outside the snapshot"
                    elif isHandlerType creation.Type && isSource source.File && not (isHttpClientSetup path) then
                        report
                            "TRUST.handler-factory-allowlist"
                            line
                            (sprintf "upstream handlers and AddHttpClient belong only in CopilotHttpClientSetup.cs (found %s)" (typeName creation.Type))

                | :? IInvocationOperation as invocation ->
                    let line = RuleLocation.lineOfNode invocation.Syntax
                    let target = invocation.TargetMethod

                    if
                        not inSnapshot
                        && target.MethodKind <> MethodKind.DelegateInvoke
                        && not (isNull target.ContainingType)
                        && isX509StoreType target.ContainingType
                        && storeMutationNames.Contains target.Name
                    then
                        report
                            "TRUST.banned-store-access"
                            line
                            (sprintf "invoking X509Store.%s is banned outside the snapshot" target.Name)

                    if
                        String.Equals(target.Name, "AddHttpClient", StringComparison.Ordinal)
                        && isSource source.File
                        && not (isHttpClientSetup path)
                    then
                        report
                            "TRUST.handler-factory-allowlist"
                            line
                            "AddHttpClient belongs only in CopilotHttpClientSetup.cs"

                    if
                        String.Equals(target.Name, "CreateClient", StringComparison.Ordinal)
                        && not (isTests source.File)
                        && invocation.Arguments.Length > 0
                        && not (isHttpClientSetupField invocation.Arguments.[0].Value)
                    then
                        report
                            "TRUST.create-client-constant"
                            line
                            "CreateClient name must be a const field of CopilotHttpClientSetup"

                | :? IAssignmentOperation as assignment ->
                    match assignmentTargetName assignment.Target with
                    | Some name when isChainPolicyTarget name ->
                        report
                            "TRUST.banned-store-access"
                            (RuleLocation.lineOfNode assignment.Syntax)
                            (sprintf "assignment to '%s' is banned outside the snapshot" name)
                    | _ -> ()

                | _ -> ()

        for node in source.Tree.GetRoot().DescendantNodes() do
            match node with
            | :? ObjectCreationExpressionSyntax
            | :? InvocationExpressionSyntax
            | :? AssignmentExpressionSyntax ->
                inspectOperation (Option.ofObj (model.GetOperation(node)))
            | _ -> ()

    let private symbolNamesIn (source: ScanSource) : HashSet<string> =
        let names = HashSet<string>(StringComparer.Ordinal)
        let model = source.SemanticModel

        for node in source.Tree.GetRoot().DescendantNodes() do
            match node with
            | :? SimpleNameSyntax as simpleName ->
                let symbol = model.GetSymbolInfo(simpleName).Symbol

                if not (isNull symbol) then
                    names.Add symbol.Name |> ignore

                    if not (isNull symbol.ContainingType) then
                        names.Add symbol.ContainingType.Name |> ignore
            | _ -> ()

        names

    let run (set: CompilationSet) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        let allowlistPresent (relativePath: string) =
            set.Sources
            |> List.exists (fun source -> String.Equals(source.File.RelativePath, relativePath, StringComparison.Ordinal))

        let sourceFor (relativePath: string) =
            set.Sources
            |> List.tryFind (fun source -> String.Equals(source.File.RelativePath, relativePath, StringComparison.Ordinal))

        for source in set.Sources do
            checkTokens source findings

            if isSnapshot source.File.RelativePath then
                checkSnapshot source findings
            else
                checkSymbols source findings
                checkOperations source findings

            checkDeclarationNames source findings

        if plan.FixtureMode then
            ()
        else
            ()

        let hasSourceArea = System.IO.Directory.Exists(System.IO.Path.Combine(plan.ScanRoot, "src"))

        if hasSourceArea then
            let checkAllowlist (relativePath: string) (names: string list) =
                if not (allowlistPresent relativePath) then
                    findings.Add
                        { Rule = "TRUST.allowlist-missing"
                          Path = relativePath
                          Line = 0
                          Message = "allowlisted file is missing" }
                else
                    match sourceFor relativePath with
                    | None -> ()
                    | Some source ->
                        let namesPresent = symbolNamesIn source

                        let hasCreation =
                            source.Tree.GetRoot().DescendantNodes()
                            |> Seq.exists (fun node ->
                                match node with
                                | :? ObjectCreationExpressionSyntax as creation ->
                                    match source.SemanticModel.GetTypeInfo(creation).Type with
                                    | null -> false
                                    | symbolType -> isHandlerType symbolType
                                | _ -> false)

                        let present =
                            hasCreation || names |> List.exists namesPresent.Contains

                        if not present then
                            findings.Add
                                { Rule = "TRUST.allowlist-missing"
                                  Path = relativePath
                                  Line = 0
                                  Message = "allowlisted file contains no code reference to the allowlisted symbol" }

            checkAllowlist TrustAnchorsPath [ "RemoteCertificateValidationCallback" ]
            checkAllowlist HttpClientSetupPath [ "AddHttpClient"; "SocketsHttpHandler"; "HttpClientHandler" ]

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule) |> Seq.toList
