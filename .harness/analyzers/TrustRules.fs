namespace Ghcp.Harness

open System
open System.Collections.Generic
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax
open Microsoft.CodeAnalysis.Operations
open Microsoft.CodeAnalysis.Text

module TrustRules =

    [<Literal>]
    let private SnapshotPath = "tests/Ghcp.HostTests/Platform/TrustStoreSnapshot.cs"

    [<Literal>]
    let private TrustAnchorsPath = "src/Ghcp/Features/UpstreamDispatch/UpstreamTrustAnchors.cs"

    [<Literal>]
    let private HttpClientSetupPath = "src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.cs"
    /// Goal 0020: the ui-e2e M365 seam is a partial aspect of the setup type and registers its own
    /// handler; the primary file above stays required by the allowlist.
    let private HandlerFactoryPaths =
        set [ HttpClientSetupPath
              "src/Ghcp/Features/UpstreamDispatch/CopilotHttpClientSetup.E2eSeams.cs" ]

    [<Literal>]
    let private TrustDecisionTestsPath = "tests/Ghcp.CodecTests/UpstreamTrustDecisionTests.cs"

    [<Literal>]
    let private X509 = "System.Security.Cryptography.X509Certificates"

    [<Literal>]
    let private Ssl = "System.Net.Security"

    [<Literal>]
    let private Http = "System.Net.Http"

    let private namedType ns name (symbolType: ITypeSymbol) =
        match symbolType with
        | :? INamedTypeSymbol as named ->
            named.Name = name && named.ContainingNamespace.ToDisplayString() = ns
        | _ -> false

    let private isStore (symbol: ITypeSymbol) = namedType X509 "X509Store" symbol
    let private isOpenFlags (symbol: ITypeSymbol) = namedType X509 "OpenFlags" symbol

    let private isHandler (symbolType: ITypeSymbol) =
        namedType Http "SocketsHttpHandler" symbolType || namedType Http "HttpClientHandler" symbolType

    let private isCallback = namedType Ssl "RemoteCertificateValidationCallback"

    let private storeMutationNames = set [ "Open"; "Add"; "AddRange"; "Remove"; "RemoveRange" ]
    let private policyCollectionNames = set [ "ApplicationPolicy"; "CertificatePolicy"; "CustomTrustStore"; "ExtraStore" ]
    let private collectionMutationNames = set [ "Add"; "AddRange"; "Clear"; "Insert"; "Remove"; "RemoveAt"; "RemoveRange" ]
    let private shadowTypes = set [ "OpenFlags"; "X509Store"; "StoreName"; "StoreLocation" ]

    let private parseStatement text = SyntaxFactory.ParseStatement(text)

    let private templateUsing = parseStatement "using var store = new X509Store(name, location);"
    let private templateOpen = parseStatement "store.Open(OpenFlags.ReadOnly);"

    let private templateForEach =
        parseStatement "foreach (X509Certificate2 certificate in store.Certificates) { }" :?> ForEachStatementSyntax

    let private nearestStatement (node: SyntaxNode) =
        node.AncestorsAndSelf()
        |> Seq.tryPick (function :? StatementSyntax as statement -> Some statement | _ -> None)

    let rec private unwrap (operation: IOperation) =
        match operation with
        | :? IConversionOperation as conversion when conversion.IsImplicit || conversion.Conversion.IsIdentity ->
            unwrap conversion.Operand
        | :? IParenthesizedOperation as parenthesized -> unwrap parenthesized.Operand
        | _ -> operation

    let private snapshotTemplates (source: ScanSource) =
        let model = source.SemanticModel
        let statements = source.Tree.GetRoot().DescendantNodes() |> Seq.choose (function
            | :? StatementSyntax as statement -> Some statement
            | _ -> None)
        let locals = HashSet<ISymbol>(SymbolEqualityComparer.Default)
        let allowed = HashSet<TextSpan>()

        let isApprovedStore (operation: IOperation) =
            match unwrap operation with
            | :? ILocalReferenceOperation as local -> locals.Contains local.Local
            | _ -> false

        for statement in statements do
            match statement with
            | :? LocalDeclarationStatementSyntax as declaration when SyntaxFactory.AreEquivalent(statement, templateUsing) ->
                let variable = declaration.Declaration.Variables.[0]

                match model.GetDeclaredSymbol(variable), model.GetOperation(variable.Initializer.Value) with
                | (:? ILocalSymbol as local), (:? IObjectCreationOperation as creation) when isStore creation.Type ->
                    locals.Add local |> ignore
                    allowed.Add statement.Span |> ignore
                | _ -> ()
            | :? ExpressionStatementSyntax as expression when SyntaxFactory.AreEquivalent(statement, templateOpen) ->
                match model.GetOperation(expression.Expression) with
                | :? IInvocationOperation as invocation
                    when isStore invocation.TargetMethod.ContainingType && isApprovedStore invocation.Instance ->
                    match unwrap invocation.Arguments.[0].Value with
                    | :? IFieldReferenceOperation as field when isOpenFlags field.Field.ContainingType ->
                        allowed.Add statement.Span |> ignore
                    | _ -> ()
                | _ -> ()
            | :? ForEachStatementSyntax as loop
                when SyntaxFactory.AreEquivalent(loop.Type, templateForEach.Type)
                     && loop.Identifier.ValueText = templateForEach.Identifier.ValueText
                     && SyntaxFactory.AreEquivalent(loop.Expression, templateForEach.Expression)
                     && namedType X509 "X509Certificate2" (model.GetTypeInfo(loop.Type).Type) ->
                match model.GetOperation(loop.Expression) with
                | :? IPropertyReferenceOperation as property
                    when isStore property.Property.ContainingType && isApprovedStore property.Instance ->
                    allowed.Add statement.Span |> ignore
                | _ -> ()
            | _ -> ()

        allowed

    let rec private mentionsStore (symbol: ISymbol) =
        match symbol with
        | null -> false
        | :? IAliasSymbol as alias -> mentionsStore alias.Target
        | :? ITypeSymbol as symbolType -> isStore symbolType || isOpenFlags symbolType
        | :? ILocalSymbol as local -> local.Name = "store" || isStore local.Type || isOpenFlags local.Type
        | :? IFieldSymbol as field ->
            isStore field.ContainingType || isOpenFlags field.ContainingType || isStore field.Type || isOpenFlags field.Type
        | :? IPropertySymbol as property ->
            isStore property.ContainingType || isStore property.Type || isOpenFlags property.Type
        | :? IParameterSymbol as parameter -> isStore parameter.Type || isOpenFlags parameter.Type
        | _ -> isStore symbol.ContainingType || isOpenFlags symbol.ContainingType

    let private checkSnapshot (source: ScanSource) (allowed: HashSet<TextSpan>) report =
        let model = source.SemanticModel
        let reported = HashSet<TextSpan>()

        for node in source.Tree.GetRoot().DescendantNodes() do
            let forbiddenReference =
                match node with
                | :? SimpleNameSyntax as name -> mentionsStore (model.GetSymbolInfo(name).Symbol)
                | :? VariableDeclaratorSyntax as variable -> mentionsStore (model.GetDeclaredSymbol(variable))
                | :? SingleVariableDesignationSyntax as variable -> mentionsStore (model.GetDeclaredSymbol(variable))
                | :? ImplicitObjectCreationExpressionSyntax as creation -> isStore (model.GetTypeInfo(creation).Type)
                | _ -> false

            if forbiddenReference then
                let owner =
                    match nearestStatement node with
                    | Some statement -> statement :> SyntaxNode
                    | None -> node

                if not (allowed.Contains owner.Span) && reported.Add owner.Span then
                    report
                        "TRUST.snapshot-allowlist"
                        (RuleLocation.lineOfNode owner)
                        "trust-store snapshot may use a store only in the three allowlisted statements"

    let private checkDeclarationNames (source: ScanSource) report =
        let model = source.SemanticModel

        for node in source.Tree.GetRoot().DescendantNodes() do
            let declaredType =
                match node with
                | :? BaseTypeDeclarationSyntax as declaration -> model.GetDeclaredSymbol(declaration)
                | :? DelegateDeclarationSyntax as declaration -> model.GetDeclaredSymbol(declaration)
                | _ -> null

            if not (isNull declaredType) && shadowTypes.Contains declaredType.Name then
                let line = RuleLocation.lineOfNode node

                report
                    "TRUST.shadow-trust-type"
                    line
                    (sprintf "declaring trust-store type '%s' shadows the BCL type" declaredType.Name)

                if declaredType.Name = "X509Store" && source.File.RelativePath <> SnapshotPath then
                    report "TRUST.banned-store-access" line "declaring a replacement X509Store is banned"

            match node with
            | :? MethodDeclarationSyntax as declaration ->
                let symbol = model.GetDeclaredSymbol(declaration)

                if not (isNull symbol) && symbol.IsExtensionMethod && symbol.Name = "Open" then
                    report
                        "TRUST.shadow-trust-type"
                        (RuleLocation.lineOfNode node)
                        "extension method named 'Open' is banned by trust-guard"
            | _ -> ()

    let private checkTokens (source: ScanSource) report =
        for token in source.Tree.GetRoot().DescendantTokens() do
            let isIdentifierOrKeyword = token.IsKind(SyntaxKind.IdentifierToken) || SyntaxFacts.IsKeywordKind(token.Kind())

            if isIdentifierOrKeyword && token.Text <> token.ValueText then
                report
                    "TRUST.unicode-escape"
                    (RuleLocation.lineOfToken token)
                    (sprintf "token '%s' decodes to '%s' via an escape or prefix" token.Text token.ValueText)

            if RuleOperations.isStringToken token then
                let literal = ParsedText.ofSyntaxValueText token

                for name, banned in RuleTable.trustBannedNames do
                    if ParsedText.contains(literal, banned) then
                        report
                            "TRUST.banned-name-literal"
                            (RuleLocation.lineOfToken token)
                            (sprintf "string literal names banned trust API '%s'" name)

    let private checkSymbols (source: ScanSource) report =
        let model = source.SemanticModel
        let isSource = source.File.Area = "src"
        let mutable hasRemoteCallback = false
        let mutable hasHandlerReference = false

        for node in source.Tree.GetRoot().DescendantNodes() do
            match node with
            | :? SimpleNameSyntax as name ->
                let symbol = model.GetSymbolInfo(name).Symbol

                if not (isNull symbol) then
                    let symbolType =
                        match symbol with
                        | :? ITypeSymbol as symbolType -> symbolType
                        | _ -> symbol.ContainingType :> ITypeSymbol

                    let line = RuleLocation.lineOfNode name

                    if isHandler symbolType then
                        hasHandlerReference <- true

                    match symbol with
                    | :? ITypeSymbol as named when isStore named && source.File.RelativePath <> SnapshotPath ->
                        // Same-line type occurrences are separate findings; the host deduplicates across configurations.
                        let column = name.GetLocation().GetLineSpan().StartLinePosition.Character + 1
                        report
                            "TRUST.banned-store-access"
                            line
                            (sprintf "X509Store type reference at column %d is banned outside the snapshot template" column)
                    | _ -> ()

                    if namedType Ssl "SslStreamCertificateContext" symbolType then
                        report "TRUST.banned-certificate-context" line "banned server certificate context type 'SslStreamCertificateContext'"

                    let isVerificationFlag = namedType X509 "X509VerificationFlags" symbolType
                    let isCertificateTrust =
                        namedType Ssl "SslCertificateTrust" symbolType
                        || match symbol with
                           | :? IPropertySymbol as property -> namedType Ssl "SslCertificateTrust" property.Type
                           | _ -> false

                    if
                        isCertificateTrust
                        || (isVerificationFlag && symbol.Name = "AllowUnknownCertificateAuthority")
                        || (namedType Http "HttpClientHandler" symbol.ContainingType
                            && (symbol.Name = "DangerousAcceptAnyServerCertificateValidator"
                                || symbol.Name = "ServerCertificateCustomValidationCallback"))
                    then
                        report
                            "TRUST.banned-store-access"
                            line
                            (sprintf "banned certificate-store or validation API '%s'" symbol.Name)

                    if isVerificationFlag && isSource then
                        report "TRUST.banned-verification-flags" line "banned verification-flag override"

                    if
                        namedType X509 "X509KeyStorageFlags" symbol.ContainingType
                        && (symbol.Name = "PersistKeySet" || symbol.Name = "MachineKeySet")
                    then
                        report
                            "TRUST.macos-key-storage"
                            line
                            (sprintf "PKCS#12 persistence flag '%s' is banned; load with default flags" symbol.Name)

                    let callbackReference =
                        isCallback symbolType
                        || match symbol with
                           | :? IPropertySymbol as property ->
                               property.Name = "RemoteCertificateValidationCallback" && isCallback property.Type
                           | _ -> false

                    if callbackReference then
                        hasRemoteCallback <- true

                        if isSource && source.File.RelativePath <> TrustAnchorsPath then
                            report
                                "TRUST.remote-callback-allowlist"
                                line
                                "RemoteCertificateValidationCallback belongs only in UpstreamTrustAnchors.cs"
            | _ -> ()

        hasRemoteCallback, hasHandlerReference

    let private isHttpClientSetupField (operation: IOperation) =
        match unwrap operation with
        | :? IFieldReferenceOperation as field ->
            let symbol = field.Field
            symbol.IsConst
            && symbol.DeclaredAccessibility = Accessibility.Public
            && symbol.Type.SpecialType = SpecialType.System_String
            && namedType "Ghcp.Features.UpstreamDispatch" "CopilotHttpClientSetup" symbol.ContainingType
        | _ -> false

    let private isAddHttpClient (method: IMethodSymbol) =
        method.Name = "AddHttpClient"
        && namedType "Microsoft.Extensions.DependencyInjection" "HttpClientFactoryServiceCollectionExtensions" method.ContainingType

    let private factoryCreateClient (source: ScanSource) (method: IMethodSymbol) (instance: IOperation) =
        if method.Name <> "CreateClient" then
            false
        elif namedType Http "IHttpClientFactory" method.ContainingType || namedType Http "HttpClientFactoryExtensions" method.ContainingType then
            true
        elif isNull instance then
            false
        else
            match source.Compilation.GetTypeByMetadataName("System.Net.Http.IHttpClientFactory") with
            | null -> false
            | factory ->
                let members = factory.GetMembers("CreateClient")
                let definition = method.OriginalDefinition

                let rec implements (receiverType: ITypeSymbol) =
                    match receiverType with
                    | :? ITypeParameterSymbol as parameter -> parameter.ConstraintTypes |> Seq.exists implements
                    | :? INamedTypeSymbol as receiver ->
                        members
                        |> Seq.exists (fun memberSymbol ->
                            let implementation = receiver.FindImplementationForInterfaceMember memberSymbol
                            not (isNull implementation)
                            && SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, definition))
                    | _ -> false

                // The interface may be introduced by the receiver, not by the class declaring the method.
                let receiverType = (unwrap instance).Type
                implements receiverType
                || (not (SymbolEqualityComparer.Default.Equals(receiverType, method.ContainingType))
                    && implements method.ContainingType)

    let rec private policyCollection (operation: IOperation) =
        let rec conditionalReceiver (operation: IOperation) =
            match operation.Parent with
            | null -> None
            | :? IConditionalAccessOperation as conditional -> policyCollection conditional.Operation
            | parent -> conditionalReceiver parent

        match unwrap operation with
        | :? IConversionOperation as conversion when conversion.Conversion.IsReference -> policyCollection conversion.Operand
        | :? IConditionalAccessInstanceOperation as instance -> conditionalReceiver instance
        | :? IPropertyReferenceOperation as property
            when namedType X509 "X509ChainPolicy" property.Property.ContainingType
                 && policyCollectionNames.Contains property.Property.Name -> Some property.Property.Name
        | _ -> None

    let rec private visitChainPolicyTargets (report: string -> IOperation -> unit) (operation: IOperation) =
        match unwrap operation with
        | :? ITupleOperation as tuple ->
            for target in tuple.Elements do
                visitChainPolicyTargets report target
        | :? IPropertyReferenceOperation as property
            when namedType X509 "X509ChainPolicy" property.Property.ContainingType
                 || (property.Property.Name = "CertificateChainPolicy"
                     && namedType Ssl "SslClientAuthenticationOptions" property.Property.ContainingType)
                 || (property.Property.Name = "ServerCertificateChain"
                     && namedType Ssl "SslServerAuthenticationOptions" property.Property.ContainingType) ->
            report property.Property.Name property
        | :? IPropertyReferenceOperation as property when property.Property.IsIndexer ->
            match policyCollection property.Instance with
            | Some name -> report name property
            | None -> ()
        | :? IDynamicMemberReferenceOperation as dynamicMember
            when dynamicMember.MemberName = "CertificateChainPolicy" || dynamicMember.MemberName = "ServerCertificateChain" ->
            // A late-bound version of either guarded assignment has no property symbol to check.
            report dynamicMember.MemberName dynamicMember
        | _ -> ()

    let private policyOperations =
        let expression text = (parseStatement text :?> ExpressionStatementSyntax).Expression

        let testSetup receiver =
            [ expression (sprintf "%s.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;" receiver)
              expression (sprintf "%s.ChainPolicy.DisableCertificateDownloads = true;" receiver) ]

        let testCollectionSetup receiver intermediate =
            [ expression (sprintf "%s.ChainPolicy.ApplicationPolicy.Add(new Oid(TestCertificateAuthority.ServerAuth));" receiver)
              expression (sprintf "%s.ChainPolicy.ExtraStore.Add(%s);" receiver intermediate) ]

        [ "Validate",
          [ expression "rebuilt.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;"
            expression "rebuilt.ChainPolicy.CustomTrustStore.Clear();"
            expression "rebuilt.ChainPolicy.CustomTrustStore.AddRange(anchors._certificates);" ]
          "RebuildPreservesPlatformPolicyAndRequiresATrustedChain", testSetup "chain" @ testCollectionSetup "chain" "intermediate!"
          "RebuildDisposesTheChainAndItsCertificatesOnBothOutcomes", testSetup "original"
          "RebuildClonesThePlatformPolicyAndChangesOnlyTrustMode",
          expression "original.ChainPolicy.RevocationFlag = X509RevocationFlag.EntireChain;"
          :: (testSetup "original" @ testCollectionSetup "original" "intermediate") ]
        |> Map.ofList

    let private isAllowedPolicyOperation (source: ScanSource) (operation: IOperation) =
        // The validator selects only custom roots; the narrowly scoped test setup exercises policy cloning.
        let path = source.File.RelativePath

        if path <> TrustAnchorsPath && path <> TrustDecisionTestsPath then
            false
        else
            match source.SemanticModel.GetEnclosingSymbol(operation.Syntax.SpanStart) with
            | :? IMethodSymbol as method
                when (path = TrustAnchorsPath && method.Name = "Validate"
                      && namedType "Ghcp.Features.UpstreamDispatch" "UpstreamTrustAnchors" method.ContainingType)
                     || (path <> TrustAnchorsPath && method.Name <> "Validate"
                         && namedType "Ghcp.CodecTests" "UpstreamTrustDecisionTests" method.ContainingType) ->
                match policyOperations.TryFind method.Name with
                | Some forms -> forms |> List.exists (fun form -> SyntaxFactory.AreEquivalent(operation.Syntax, form))
                | None -> false
            | _ -> false

    let private policyOidObservation =
        parseStatement "PolicyApplicationOids = [.. ChainPolicy.ApplicationPolicy.Cast<Oid>().Select(oid => oid.Value)];"

    let private isAllowedPolicyObservation (source: ScanSource) (operation: IOperation) =
        source.File.RelativePath = TrustDecisionTestsPath
        && (match source.SemanticModel.GetEnclosingSymbol(operation.Syntax.SpanStart) with
            | :? IMethodSymbol as method ->
                method.Name = "Dispose" && method.IsOverride
                && method.ContainingType.Name = "ObservedChain"
                && namedType "Ghcp.CodecTests" "UpstreamTrustDecisionTests" method.ContainingType.ContainingType
                && (nearestStatement operation.Syntax
                    |> Option.exists (fun statement -> SyntaxFactory.AreEquivalent(statement, policyOidObservation)))
            | _ -> false)

    let private consumesPolicyCollection isReceiver (consumer: IOperation) =
        let checkedMutation instance name =
            isReceiver instance && collectionMutationNames.Contains name && Option.isSome (policyCollection instance)

        match consumer with
        | :? IInvocationOperation as invocation -> checkedMutation invocation.Instance invocation.TargetMethod.Name
        | :? IMethodReferenceOperation as method -> checkedMutation method.Instance method.Method.Name
        | :? IPropertyReferenceOperation as access when isReceiver access.Instance ->
            let property = access.Property
            let owner = property.ContainingType

            // Indexer writes have their own check; these BCL getters do not expose the collection itself.
            (property.IsIndexer && Option.isSome (policyCollection access.Instance))
            || (property.Name = "Count"
                && (namedType "System.Security.Cryptography" "OidCollection" owner
                    || namedType "System.Collections" "CollectionBase" owner
                    || namedType "System.Collections" "ICollection" owner))
        | :? INameOfOperation -> true
        | _ -> false

    // Check the collection at its source, before an alias can hide it from the mutation checks.
    let rec private isNonEscapingPolicyCollectionUse (value: IOperation) =
        match value.Parent with
        | :? IConversionOperation as conversion when conversion.Conversion.IsReference || conversion.Conversion.IsIdentity ->
            isNonEscapingPolicyCollectionUse conversion
        | :? IParenthesizedOperation as parenthesized -> isNonEscapingPolicyCollectionUse parenthesized
        | :? IConditionalAccessOperation as conditional when obj.ReferenceEquals(conditional.WhenNotNull, value) ->
            isNonEscapingPolicyCollectionUse conditional
        | :? IConditionalAccessOperation as conditional ->
            consumesPolicyCollection (fun receiver -> unwrap receiver :? IConditionalAccessInstanceOperation) conditional.WhenNotNull
        | consumer -> consumesPolicyCollection (fun receiver -> obj.ReferenceEquals(receiver, value)) consumer

    let private checkOperations (source: ScanSource) (snapshot: HashSet<TextSpan> option) report =
        let isSource = source.File.Area = "src"
        let path = source.File.RelativePath
        let handlerAllowed = not isSource || HandlerFactoryPaths.Contains path
        let mutable hasHandlerFactory = false

        let snapshotAllows (operation: IOperation) =
            snapshot
            |> Option.exists (fun allowed ->
                nearestStatement operation.Syntax
                |> Option.exists (fun statement -> allowed.Contains statement.Span))

        let reportOperation rule (operation: IOperation) message =
            report rule (RuleLocation.lineOfNode operation.Syntax) message

        let reportPolicyAssignment name target =
            reportOperation "TRUST.banned-store-access" target (sprintf "assignment to '%s' is banned" name)

        let checkMethod (operation: IOperation) (target: IMethodSymbol) (instance: IOperation) =
            if isStore target.ContainingType && storeMutationNames.Contains target.Name && not (snapshotAllows operation) then
                reportOperation
                    "TRUST.banned-store-access"
                    operation
                    (sprintf "referencing X509Store.%s is banned outside the snapshot template" target.Name)

            if isAddHttpClient target then
                hasHandlerFactory <- true

                if not handlerAllowed then
                    reportOperation "TRUST.handler-factory-allowlist" operation "AddHttpClient belongs only in CopilotHttpClientSetup.cs"

            if collectionMutationNames.Contains target.Name then
                match policyCollection instance with
                | Some name when not (isAllowedPolicyOperation source operation) ->
                    reportOperation "TRUST.banned-store-access" operation (sprintf "mutating chain-policy collection '%s' is banned" name)
                | _ -> ()

        for operation in RuleOperations.all source do
            match operation with
            | :? IObjectCreationOperation as creation ->
                // Explicit type names outside the snapshot were already counted at the type token.
                if isStore creation.Type
                   && (path = SnapshotPath || operation.Syntax :? ImplicitObjectCreationExpressionSyntax)
                   && not (snapshotAllows operation) then
                    reportOperation "TRUST.banned-store-access" operation "constructing X509Store is banned outside the snapshot template"
                elif isHandler creation.Type then
                    hasHandlerFactory <- true

                    if not handlerAllowed then
                        reportOperation
                            "TRUST.handler-factory-allowlist"
                            operation
                            (sprintf "upstream handlers belong only in CopilotHttpClientSetup.cs (found %s)" creation.Type.Name)
            | :? IInvocationOperation as invocation ->
                let target = invocation.TargetMethod
                checkMethod operation target invocation.Instance

                if source.File.Area <> "tests" && factoryCreateClient source target invocation.Instance then
                    let namedArgument =
                        invocation.Arguments
                        |> Seq.tryFind (fun argument ->
                            not argument.IsImplicit && not (isNull argument.Parameter)
                            && argument.Parameter.Type.SpecialType = SpecialType.System_String)

                    if not (namedArgument |> Option.exists (fun argument -> isHttpClientSetupField argument.Value)) then
                        reportOperation
                            "TRUST.create-client-constant"
                            operation
                            "IHttpClientFactory.CreateClient requires a name from a public const string field of CopilotHttpClientSetup"
            | :? IMethodReferenceOperation as reference ->
                checkMethod operation reference.Method reference.Instance

                if source.File.Area <> "tests" && factoryCreateClient source reference.Method reference.Instance then
                    reportOperation
                        "TRUST.create-client-constant"
                        operation
                        "IHttpClientFactory.CreateClient must be called directly with a name from a public const string field of CopilotHttpClientSetup"
            | :? IPropertyReferenceOperation as property ->
                match policyCollection property with
                | Some name when not (isNonEscapingPolicyCollectionUse operation || isAllowedPolicyObservation source operation) ->
                    reportOperation "TRUST.banned-store-access" operation (sprintf "mutable chain-policy collection '%s' must not escape" name)
                | _ -> ()
            | :? IAssignmentOperation as assignment when not (isAllowedPolicyOperation source operation) ->
                visitChainPolicyTargets reportPolicyAssignment assignment.Target
            | _ -> ()

        hasHandlerFactory

    /// What the allowlisted files proved in one cell. Only the last cell knows whether another
    /// configuration compiled them, so the check waits for the whole matrix.
    type TrustFacts =
        { SeenTrustAnchors: bool
          HasRemoteCallback: bool
          SeenHttpClientSetup: bool
          HasHandlerFactory: bool }

    let empty =
        { SeenTrustAnchors = false
          HasRemoteCallback = false
          SeenHttpClientSetup = false
          HasHandlerFactory = false }

    let merge (left: TrustFacts) (right: TrustFacts) : TrustFacts =
        { SeenTrustAnchors = left.SeenTrustAnchors || right.SeenTrustAnchors
          HasRemoteCallback = left.HasRemoteCallback || right.HasRemoteCallback
          SeenHttpClientSetup = left.SeenHttpClientSetup || right.SeenHttpClientSetup
          HasHandlerFactory = left.HasHandlerFactory || right.HasHandlerFactory }

    /// Checks one build cell's sources and returns the allowlist facts it observed.
    let runCell (set: CompilationSet) : RuleFinding list * TrustFacts =
        let findings = ResizeArray<RuleFinding>()

        let report path rule line message =
            findings.Add { Rule = rule; Path = path; Line = line; Message = message }

        let mutable seenTrustAnchors = false
        let mutable seenHttpClientSetup = false
        let mutable hasRemoteCallback = false
        let mutable hasHandlerFactory = false

        for source in set.Sources do
            let path = source.File.RelativePath
            let emit = report path
            let snapshot =
                if path = SnapshotPath then Some(snapshotTemplates source) else None

            checkTokens source emit
            checkDeclarationNames source emit
            snapshot |> Option.iter (fun allowed -> checkSnapshot source allowed emit)

            let callback, handler = checkSymbols source emit
            let factory = checkOperations source snapshot emit

            if path = TrustAnchorsPath then
                seenTrustAnchors <- true
                hasRemoteCallback <- hasRemoteCallback || callback
            elif path = HttpClientSetupPath then
                seenHttpClientSetup <- true
                hasHandlerFactory <- hasHandlerFactory || handler || factory

        let facts =
            { SeenTrustAnchors = seenTrustAnchors
              HasRemoteCallback = hasRemoteCallback
              SeenHttpClientSetup = seenHttpClientSetup
              HasHandlerFactory = hasHandlerFactory }

        List.ofSeq findings, facts

    /// The allowlist findings, judged once the whole matrix has been scanned.
    let allowlistFindings (facts: TrustFacts) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        let report path rule line message =
            findings.Add { Rule = rule; Path = path; Line = line; Message = message }

        if System.IO.Directory.Exists(System.IO.Path.Combine(plan.ScanRoot, "src")) then
            let require path seen present =
                if not seen then
                    report path "TRUST.allowlist-missing" 0 "allowlisted file is missing"
                elif not present then
                    report path "TRUST.allowlist-missing" 0 "allowlisted file contains no code reference to the allowlisted symbol"

            require TrustAnchorsPath facts.SeenTrustAnchors facts.HasRemoteCallback
            require HttpClientSetupPath facts.SeenHttpClientSetup facts.HasHandlerFactory

        List.ofSeq findings