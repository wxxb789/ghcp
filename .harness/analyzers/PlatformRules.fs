namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax
open Microsoft.CodeAnalysis.Operations
open Microsoft.CodeAnalysis.Text

module PlatformRules =

    let private osSymbols = set [ "WINDOWS_UWP"; "WINDOWS"; "LINUX"; "MACOS"; "OSX"; "ANDROID"; "IOS"; "TVOS" ]

    let private runtimeInformationMembers =
        set [ "IsOSPlatform"; "OSDescription"; "OSArchitecture"; "RuntimeIdentifier" ]

    let private interopAttributes =
        set [ "LibraryImportAttribute"; "DllImportAttribute"; "UnmanagedCallersOnlyAttribute" ]

    let private brokerTypes = set [ "WinRtM365TokenBroker"; "MsalRuntimeM365TokenBroker" ]

    [<Literal>]
    let private Interop = "System.Runtime.InteropServices"

    [<Literal>]
    let private PlatformRegistration = "src/Ghcp/Platform/PlatformRegistration.cs"

    [<Literal>]
    let private M365BrokerChain = "src/Ghcp/Features/M365BrokerCredential/M365BrokerChain.cs"

    [<Literal>]
    let private M365BrokerCredential = "src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs"

    let private isNamed (ns: string) (name: string) (symbol: INamedTypeSymbol) =
        not (isNull symbol) && symbol.Name = name && symbol.ContainingNamespace.ToDisplayString() = ns

    let private startsWithIs (symbol: ISymbol) =
        ParsedText.startsWith(ParsedText.ofSyntaxValueText symbol, RuleTable.is)

    let private checkDirectives (root: SyntaxNode) report =
        for trivia in root.DescendantTrivia(descendIntoTrivia = true) do
            let condition, node =
                match trivia.GetStructure() with
                | :? IfDirectiveTriviaSyntax as directive -> directive.Condition, directive :> SyntaxNode
                | :? ElifDirectiveTriviaSyntax as directive -> directive.Condition, directive :> SyntaxNode
                | _ -> null, null

            if not (isNull condition) then
                for token in condition.DescendantTokens() do
                    if token.IsKind(SyntaxKind.IdentifierToken) && osSymbols.Contains token.ValueText then
                        report
                            "R9.platform-directive"
                            node
                            (sprintf "conditional compilation on %s outside a Platform/ folder" token.ValueText)

    let private checkSource (source: ScanSource) (findings: ResizeArray<RuleFinding>) =
        let file = source.File
        let path = file.RelativePath
        let root = source.Tree.GetRoot()
        let model = source.SemanticModel
        let platformFile = file.IsPlatformFile
        let testFile = file.Area = "tests"
        let superviseNativeLoad = file.Area = "src"
        let fileName = Path.GetFileNameWithoutExtension path
        let aspectName = Path.GetFileNameWithoutExtension fileName
        let checkConcrete =
            not testFile
            && path <> PlatformRegistration
            && not (platformFile && (brokerTypes.Contains fileName || brokerTypes.Contains aspectName))
        let checkSeam = not testFile && not platformFile && path <> M365BrokerChain && path <> M365BrokerCredential
        let reported = HashSet<string * TextSpan>()

        let report rule (node: SyntaxNode) message =
            if reported.Add((rule, node.Span)) then
                findings.Add { Rule = rule; Path = path; Line = RuleLocation.lineOfNode node; Message = message }

        let checkNativeLibrary node (symbol: INamedTypeSymbol) =
            if not platformFile && isNamed Interop "NativeLibrary" symbol then
                report "R9.interop-outside-platform" node "NativeLibrary belongs under Platform/"

        let rec checkBroker node (symbol: ITypeSymbol) =
            match symbol with
            | :? INamedTypeSymbol as named ->
                if checkConcrete && brokerTypes.Contains named.Name then
                    report
                        "R9.broker-type"
                        node
                        (sprintf "concrete token broker type '%s' belongs in PlatformRegistration" named.Name)

                if checkSeam && named.Name = "IM365TokenBroker" then
                    report "R9.broker-seam" node "only the M365 credential slice consumes token brokers"

                for argument in named.TypeArguments do
                    checkBroker node argument
            | :? IArrayTypeSymbol as array -> checkBroker node array.ElementType
            | _ -> ()

        let rec checkSymbol node (symbol: ISymbol) =
            match symbol with
            | null -> ()
            | :? IAliasSymbol as alias -> checkSymbol node alias.Target
            | _ ->
                let containing = symbol.ContainingType

                if superviseNativeLoad then
                    match symbol with
                    | :? IMethodSymbol as methodSymbol
                        when isNamed Interop "NativeLibrary" methodSymbol.ContainingType
                             && (methodSymbol.Name = "Load" || methodSymbol.Name = "TryLoad") ->
                        report
                            "R9.native-library-load"
                            node
                            "Native loads must use an explicit platform loader with pinned search flags"
                    | _ -> ()

                if not platformFile then
                    if isNamed "System" "OperatingSystem" containing && startsWithIs symbol then
                        report
                            "R9.os-check-outside-platform"
                            node
                            (sprintf "OperatingSystem.%s is an OS check outside a Platform/ folder" symbol.Name)
                    elif isNamed Interop "RuntimeInformation" containing && runtimeInformationMembers.Contains symbol.Name then
                        report
                            "R9.os-check-outside-platform"
                            node
                            (sprintf "RuntimeInformation.%s is an OS check outside a Platform/ folder" symbol.Name)
                    elif isNamed "System" "Environment" containing && symbol.Name = "OSVersion" then
                        report "R9.os-check-outside-platform" node "Environment.OSVersion is an OS check outside a Platform/ folder"

                    checkNativeLibrary node containing

                    match symbol with
                    | :? INamedTypeSymbol as named -> checkNativeLibrary node named
                    | _ -> ()

                if checkConcrete || checkSeam then
                    checkBroker node containing

                    match symbol with
                    | :? ITypeSymbol as symbolType -> checkBroker node symbolType
                    | _ -> ()

        if not platformFile then
            checkDirectives root report

        for node in root.DescendantNodes() do
            match node with
            | :? AttributeSyntax as attribute when not platformFile ->
                match model.GetTypeInfo(attribute).Type with
                | :? INamedTypeSymbol as named
                    when named.ContainingNamespace.ToDisplayString() = Interop && interopAttributes.Contains named.Name ->
                    report
                        "R9.interop-outside-platform"
                        attribute
                        (sprintf "native interop attribute '%s' belongs under Platform/" named.Name)
                | _ -> ()
            | :? FunctionPointerTypeSyntax as pointer when not platformFile ->
                report "R9.interop-outside-platform" pointer "native interop function pointer belongs under Platform/"
            | :? UsingDirectiveSyntax as directive
                when superviseNativeLoad && not (isNull directive.Name)
                     && directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) ->
                match model.GetSymbolInfo(directive.Name).Symbol with
                | :? INamedTypeSymbol as named when isNamed Interop "NativeLibrary" named ->
                    report
                        "R9.native-library-load"
                        directive
                        "Native loads must use an explicit platform loader with pinned search flags"
                | _ -> ()
            | :? SimpleNameSyntax as name ->
                let info = model.GetSymbolInfo(name)

                if not (isNull info.Symbol) then
                    checkSymbol name info.Symbol
                else
                    match name with
                    | :? IdentifierNameSyntax as identifier -> checkSymbol name (model.GetAliasInfo(identifier))
                    | _ -> ()

                    for candidate in info.CandidateSymbols do
                        checkSymbol name candidate
            | _ -> ()

        if checkConcrete || checkSeam then
            for operation in RuleOperations.all source do
                match operation with
                | :? IVariableDeclaratorOperation as declarator -> checkBroker operation.Syntax declarator.Symbol.Type
                | _ -> checkBroker operation.Syntax operation.Type

    let run (set: CompilationSet) (_plan: ScanPlan) : RuleFinding list =
        let scan sources = async {
            let findings = ResizeArray<RuleFinding>()
            for source in sources do checkSource source findings
            return findings }

        set.Sources
        |> List.groupBy _.Compilation
        |> List.map (snd >> scan)
        |> fun jobs -> Async.Parallel(jobs, maxDegreeOfParallelism = min 4 Environment.ProcessorCount)
        |> Async.RunSynchronously
        |> Seq.collect id
        |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule)
        |> Seq.toList