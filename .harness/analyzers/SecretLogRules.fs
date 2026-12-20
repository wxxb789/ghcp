namespace Ghcp.Harness

open System
open System.Collections.Generic
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp
open Microsoft.CodeAnalysis.CSharp.Syntax

module SecretLogRules =

    [<Literal>]
    let private RuleId = "SECRETLOG.banned-placeholder"

    let private bannedWords =
        set [ "token"; "tokens"; "authorization"; "bearer"; "password"; "prompt"; "body" ]

    let private counterSequences =
        [ [ "input"; "tokens" ]
          [ "output"; "tokens" ]
          [ "prompt"; "tokens" ]
          [ "token"; "count" ]
          [ "body"; "bytes" ] ]

    let private templateDiagnosticIds = HashSet<string>([ "SYSLIB1014"; "SYSLIB1015" ], StringComparer.OrdinalIgnoreCase)

    let private isLoggingAttribute name (attribute: AttributeData) =
        not (isNull attribute.AttributeClass)
        && attribute.AttributeClass.Name = name
        && attribute.AttributeClass.ContainingNamespace.ToDisplayString() = "Microsoft.Extensions.Logging"

    let private bannedWord (name: string) : string option =
        let words = Identifier.words name

        if List.contains words counterSequences then
            None
        else
            words |> List.tryFind bannedWords.Contains

    let private messageArgument (source: ScanSource) (attribute: AttributeData) =
        match attribute.ApplicationSyntaxReference.GetSyntax() with
        | :? AttributeSyntax as syntax
            when not (isNull syntax.ArgumentList) && not (isNull attribute.AttributeConstructor) ->
            let arguments = syntax.ArgumentList.Arguments

            let propertyArgument =
                arguments
                |> Seq.tryFind (fun argument ->
                    not (isNull argument.NameEquals) && argument.NameEquals.Name.Identifier.ValueText = "Message")

            let message =
                propertyArgument
                |> Option.orElseWith (fun () ->
                    arguments
                    |> Seq.indexed
                    |> Seq.tryPick (fun (index, argument) ->
                        if not (isNull argument.NameEquals) then
                            None
                        elif not (isNull argument.NameColon) then
                            if argument.NameColon.Name.Identifier.ValueText = "message" then Some argument else None
                        elif index < attribute.AttributeConstructor.Parameters.Length
                             && attribute.AttributeConstructor.Parameters.[index].Name = "message" then
                            Some argument
                        else
                            None))

            message
            |> Option.map (fun argument ->
                argument, source.SemanticModel.GetConstantValue(argument.Expression))
        | _ -> None

    let private projectedProperties (parameter: IParameterSymbol) (projection: AttributeData) =
        let isTransitive (attribute: AttributeData) =
            attribute.NamedArguments
            |> Seq.exists (fun argument -> argument.Key = "Transitive" && obj.Equals(argument.Value.Value, true))

        let visited = HashSet<ISymbol * bool>(HashIdentity.Structural)

        let rec walk (projectionType: ITypeSymbol) transitive =
            seq {
                if visited.Add((projectionType, transitive)) then
                    for memberSymbol in projectionType.GetMembers() do
                        match memberSymbol with
                        | :? IPropertySymbol as property
                            when property.DeclaredAccessibility = Accessibility.Public
                                 && not property.IsStatic
                                 && not property.IsIndexer
                                 && not (isNull property.GetMethod)
                                 && property.GetMethod.DeclaredAccessibility = Accessibility.Public ->
                            let attributes = property.GetAttributes()

                            if not (attributes |> Seq.exists (isLoggingAttribute "LogPropertyIgnoreAttribute")) then
                                yield property

                                match attributes |> Seq.tryFind (isLoggingAttribute "LogPropertiesAttribute") with
                                | Some nested -> yield! walk property.Type (transitive || isTransitive nested)
                                | None when transitive -> yield! walk property.Type true
                                | None -> ()
                        | _ -> ()

                    if not (isNull projectionType.BaseType) then
                        yield! walk projectionType.BaseType transitive

                    if projectionType.TypeKind = TypeKind.Interface then
                        for baseInterface in projectionType.Interfaces do
                            yield! walk baseInterface transitive
            }

        walk parameter.Type (isTransitive projection)

    let private checkTemplateDiagnosticPolicy (set: CompilationSet) (findings: ResizeArray<RuleFinding>) =
        for project, _, _ in set.Projects do
            let _, _, noWarn = ProjectCompilation.diagnosticsConfiguration project

            for id in noWarn do
                if templateDiagnosticIds.Contains id then
                    findings.Add
                        { Rule = "SCAN.compilation-error"
                          Path = project.RelativePath
                          Line = 0
                          Message = sprintf "%s cannot be disabled in NoWarn; it enforces LoggerMessage template binding" id }

    let private checkSource (source: ScanSource) (findings: ResizeArray<RuleFinding>) =
        let model = source.SemanticModel
        let root = source.Tree.GetRoot()

        let report rule node message =
            findings.Add
                { Rule = rule
                  Path = source.File.RelativePath
                  Line = RuleLocation.lineOfNode node
                  Message = message }

        for trivia in root.DescendantTrivia(descendIntoTrivia = true) do
            match trivia.GetStructure() with
            | :? PragmaWarningDirectiveTriviaSyntax as pragma
                when pragma.IsActive && pragma.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword) ->
                let suppressesTemplateDiagnostic (code: ExpressionSyntax) =
                    match code with
                    | :? IdentifierNameSyntax as identifier -> templateDiagnosticIds.Contains identifier.Identifier.ValueText
                    | _ -> false

                if pragma.ErrorCodes.Count = 0 || (pragma.ErrorCodes |> Seq.exists suppressesTemplateDiagnostic) then
                    report "SCAN.compilation-error" pragma "LoggerMessage template-binding diagnostics cannot be suppressed"
            | _ -> ()

        for node in root.DescendantNodes() do
            match node with
            | :? MethodDeclarationSyntax as declaration ->
                let methodSymbol = model.GetDeclaredSymbol(declaration)

                if not (isNull methodSymbol) then
                    let loggerAttribute =
                        methodSymbol.GetAttributes()
                        |> Seq.tryFind (fun attribute ->
                            let location = attribute.ApplicationSyntaxReference
                            isLoggingAttribute "LoggerMessageAttribute" attribute
                            && not (isNull location)
                            && obj.ReferenceEquals(location.SyntaxTree, source.Tree)
                            && declaration.Span.Contains location.Span)

                    match loggerAttribute with
                    | Some attribute ->
                        // The generator parses the bound Message (including constants in other files).
                        // Its unsuppressed SYSLIB1014/1015 diagnostics enforce template/parameter agreement.
                        match messageArgument source attribute with
                        | Some(argument, constant) when constant.HasValue && isNull methodSymbol.PartialImplementationPart ->
                            report "SCAN.compilation-error" argument "LoggerMessage has a bound template but no generated implementation"
                        | _ -> ()

                        for parameter in declaration.ParameterList.Parameters do
                            let symbol = model.GetDeclaredSymbol(parameter)

                            if not (isNull symbol) then
                                match bannedWord symbol.Name with
                                | Some word ->
                                    report RuleId parameter (sprintf "parameter '%s' exposes the banned word '%s'" symbol.Name word)
                                | None -> ()

                                match symbol.GetAttributes() |> Seq.tryFind (isLoggingAttribute "LogPropertiesAttribute") with
                                | Some projection ->
                                    for property in projectedProperties symbol projection do
                                        match bannedWord property.Name with
                                        | Some word ->
                                            report
                                                RuleId
                                                parameter
                                                (sprintf "property '%s' logged via '%s' exposes the banned word '%s'" property.Name symbol.Name word)
                                        | None -> ()
                                | None -> ()
                    | None -> ()
            | _ -> ()

    let run (set: CompilationSet) (_plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        checkTemplateDiagnosticPolicy set findings

        for source in set.Sources do
            checkSource source findings

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Message) |> Seq.toList