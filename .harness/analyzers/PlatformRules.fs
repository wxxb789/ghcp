namespace Ghcp.Harness

open System
open System.IO
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax

module PlatformRules =

    let private osSymbols = set [ "WINDOWS_UWP"; "WINDOWS"; "LINUX"; "MACOS"; "OSX"; "ANDROID"; "IOS"; "TVOS" ]

    let private runtimeInformationMembers =
        set [ "IsOSPlatform"; "OSDescription"; "OSArchitecture"; "RuntimeIdentifier" ]

    let private interopAttributes =
        set [ "LibraryImportAttribute"; "DllImportAttribute"; "UnmanagedCallersOnlyAttribute" ]

    let private brokerTypes = set [ "WinRtM365TokenBroker"; "MsalRuntimeM365TokenBroker" ]

    let private brokerFileNames = set [ "WinRtM365TokenBroker"; "MsalRuntimeM365TokenBroker" ]

    [<Literal>]
    let private PlatformRegistration = "src/Ghcp/Platform/PlatformRegistration.cs"

    [<Literal>]
    let private M365BrokerChain = "src/Ghcp/Features/M365BrokerCredential/M365BrokerChain.cs"

    [<Literal>]
    let private M365BrokerCredential = "src/Ghcp/Features/M365BrokerCredential/M365BrokerCredential.cs"

    let private containingTypeName (symbol: ISymbol) : string =
        if isNull symbol.ContainingType then
            ""
        else
            symbol.ContainingType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)

    let private isTypeNamed (name: string) (symbol: ISymbol) : bool =
        match symbol with
        | :? ITypeSymbol as symbolType ->
            match symbolType with
            | :? INamedTypeSymbol as named -> String.Equals(named.Name, name, StringComparison.Ordinal)
            | _ -> false
        | _ -> false

    let private isBrokerType (symbol: ISymbol) : bool =
        brokerTypes.Contains symbol.Name || isTypeNamed "WinRtM365TokenBroker" symbol || isTypeNamed "MsalRuntimeM365TokenBroker" symbol

    let private isPlatformRegistration (path: string) =
        String.Equals(path, PlatformRegistration, StringComparison.Ordinal)

    let private isTests (file: FilePlan) =
        String.Equals(file.Area, "tests", StringComparison.Ordinal)

    let private startsWithIs (name: string) : bool =
        match Identifier.words name with
        | head :: _ -> String.Equals(head, "is", StringComparison.Ordinal)
        | [] -> false

    let private checkDirectives (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        for trivia in source.Tree.GetRoot().DescendantTrivia(descendIntoTrivia = true) do
            match trivia.GetStructure() with
            | :? IfDirectiveTriviaSyntax as directive ->
                for token in directive.Condition.DescendantTokens() do
                    if token.IsKind(SyntaxKind.IdentifierToken) && osSymbols.Contains token.ValueText then
                        findings.Add
                            { Rule = "R9.platform-directive"
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfNode directive
                              Message = sprintf "conditional compilation on %s outside a Platform/ folder" token.ValueText }
            | :? ElifDirectiveTriviaSyntax as directive ->
                for token in directive.Condition.DescendantTokens() do
                    if token.IsKind(SyntaxKind.IdentifierToken) && osSymbols.Contains token.ValueText then
                        findings.Add
                            { Rule = "R9.platform-directive"
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfNode directive
                              Message = sprintf "conditional compilation on %s outside a Platform/ folder" token.ValueText }
            | _ -> ()

    let private checkInterop (source: ScanSource) (findings: ResizeArray<RuleFinding>) : unit =
        let model = source.SemanticModel

        for node in source.Tree.GetRoot().DescendantNodes() do
            match node with
            | :? AttributeSyntax as attribute ->
                let symbolType = model.GetTypeInfo(attribute).Type

                let name =
                    match symbolType with
                    | :? INamedTypeSymbol as named -> named.Name
                    | _ -> ""

                if interopAttributes.Contains name then
                    findings.Add
                        { Rule = "R9.interop-outside-platform"
                          Path = source.File.RelativePath
                          Line = RuleLocation.lineOfNode attribute
                          Message = sprintf "native interop attribute '%s' belongs under Platform/" name }
            | :? FunctionPointerTypeSyntax as pointer ->
                findings.Add
                    { Rule = "R9.interop-outside-platform"
                      Path = source.File.RelativePath
                      Line = RuleLocation.lineOfNode pointer
                      Message = "native interop function pointer belongs under Platform/" }
            | :? SimpleNameSyntax as simpleName ->
                let symbol = model.GetSymbolInfo(simpleName).Symbol

                if not (isNull symbol) then
                    if
                        String.Equals(containingTypeName symbol, "System.Runtime.InteropServices.NativeLibrary", StringComparison.Ordinal)
                    then
                        findings.Add
                            { Rule = "R9.interop-outside-platform"
                              Path = source.File.RelativePath
                              Line = RuleLocation.lineOfNode simpleName
                              Message = "NativeLibrary belongs under Platform/" }
            | _ -> ()

    let run (set: CompilationSet) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        for source in set.Sources do
            let file = source.File
            let path = file.RelativePath
            let model = source.SemanticModel
            let platformFile = file.IsPlatformFile
            let testPath = isTests file
            let fileName = Path.GetFileNameWithoutExtension path

            if not platformFile then
                checkDirectives source findings
                checkInterop source findings

            let report rule line message =
                findings.Add
                    { Rule = rule
                      Path = path
                      Line = line
                      Message = message }

            for node in source.Tree.GetRoot().DescendantNodes() do
                match node with
                | :? SimpleNameSyntax as simpleName ->
                    let symbol = model.GetSymbolInfo(simpleName).Symbol

                    if not (isNull symbol) then
                        let line = RuleLocation.lineOfNode simpleName
                        let containing = containingTypeName symbol

                        if not platformFile then
                            if
                                String.Equals(containing, "System.OperatingSystem", StringComparison.Ordinal)
                                && startsWithIs symbol.Name
                            then
                                report
                                    "R9.os-check-outside-platform"
                                    line
                                    (sprintf "%s.%s is an OS check outside a Platform/ folder" containing symbol.Name)

                            if
                                String.Equals(containing, "System.Runtime.InteropServices.RuntimeInformation", StringComparison.Ordinal)
                                && runtimeInformationMembers.Contains symbol.Name
                            then
                                report
                                    "R9.os-check-outside-platform"
                                    line
                                    (sprintf "RuntimeInformation.%s is an OS check outside a Platform/ folder" symbol.Name)

                            if
                                String.Equals(containing, "System.Environment", StringComparison.Ordinal)
                                && String.Equals(symbol.Name, "OSVersion", StringComparison.Ordinal)
                            then
                                report
                                    "R9.os-check-outside-platform"
                                    line
                                    "Environment.OSVersion is an OS check outside a Platform/ folder"

                        if
                            not testPath
                            && not (isPlatformRegistration path)
                            && not (platformFile && brokerFileNames.Contains fileName)
                            && isBrokerType symbol
                        then
                            report
                                "R9.broker-type"
                                line
                                (sprintf "concrete token broker type '%s' belongs in PlatformRegistration" symbol.Name)

                        if
                            not testPath
                            && not platformFile
                            && not (String.Equals(path, M365BrokerChain, StringComparison.Ordinal))
                            && not (String.Equals(path, M365BrokerCredential, StringComparison.Ordinal))
                            && (String.Equals(symbol.Name, "IM365TokenBroker", StringComparison.Ordinal)
                                || isTypeNamed "IM365TokenBroker" symbol)
                        then
                            report "R9.broker-seam" line "only the M365 credential slice consumes token brokers"
                | _ -> ()

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Rule) |> Seq.toList
