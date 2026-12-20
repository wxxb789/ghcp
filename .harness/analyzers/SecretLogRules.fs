namespace Ghcp.Harness

open System
open Microsoft.CodeAnalysis
open Microsoft.CodeAnalysis.CSharp.Syntax

module SecretLogRules =

    [<Literal>]
    let private RuleId = "SECRETLOG.banned-placeholder"

    /// Whole placeholder words that name a credential or a payload, never a count.
    let private bannedWords =
        set [ "token"; "tokens"; "authorization"; "bearer"; "password"; "prompt"; "body" ]

    /// Counter placeholders allowed by exact word sequences (`Identifier.words`).
    let private counterSequences =
        [ [ "input"; "tokens" ]
          [ "output"; "tokens" ]
          [ "prompt"; "tokens" ]
          [ "token"; "count" ]
          [ "body"; "bytes" ] ]

    let private isLoggerMessageAttribute (attribute: AttributeData) : bool =
        not (isNull attribute.AttributeClass)
        && String.Equals(attribute.AttributeClass.Name, "LoggerMessageAttribute", StringComparison.Ordinal)
        && String.Equals(
            attribute.AttributeClass.ContainingNamespace.ToDisplayString(),
            "Microsoft.Extensions.Logging",
            StringComparison.Ordinal
        )

    let private bannedWord (name: string) : string option =
        let words = Identifier.words name

        if List.contains words counterSequences then
            None
        else
            words |> List.tryFind (fun word -> bannedWords.Contains word)

    let run (set: CompilationSet) (plan: ScanPlan) : RuleFinding list =
        let findings = ResizeArray<RuleFinding>()

        for source in set.Sources do
            let model = source.SemanticModel

            for node in source.Tree.GetRoot().DescendantNodes() do
                match node with
                | :? MethodDeclarationSyntax as methodDeclaration ->
                    let methodSymbol = model.GetDeclaredSymbol(methodDeclaration)

                    if
                        not (isNull methodSymbol)
                        && methodSymbol.GetAttributes() |> Seq.exists isLoggerMessageAttribute
                    then
                        for parameter in methodDeclaration.ParameterList.Parameters do
                            match bannedWord parameter.Identifier.ValueText with
                            | Some word ->
                                findings.Add
                                    { Rule = RuleId
                                      Path = source.File.RelativePath
                                      Line = RuleLocation.lineOfNode parameter
                                      Message =
                                        sprintf
                                            "parameter '%s' exposes the banned word '%s'"
                                            parameter.Identifier.ValueText
                                            word }
                            | None -> ()
                | _ -> ()

        findings |> Seq.sortBy (fun finding -> finding.Path, finding.Line, finding.Message) |> Seq.toList
